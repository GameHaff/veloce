using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;
using Veloce.Core.Metadata;

namespace Veloce.Management
{
    /// <summary>
    /// Reads the descriptions Windows itself keeps for services (the "Description" shown in
    /// services.msc), executables (file description and company) and AppX packages (manifest).
    /// Used for items Veloce has no curated explanation for. These texts come in the Windows
    /// display language, not the app language, and never imply a removal recommendation.
    /// Every lookup is best effort: failures return null.
    /// </summary>
    public static class SystemDescriptionProvider
    {
        private static readonly ConcurrentDictionary<string, string?> IndirectCache = new(StringComparer.OrdinalIgnoreCase);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

        // ------------------------------------------------------------------ services

        public static SystemItemInfo? GetServiceInfo(string serviceName)
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(serviceName)) return null;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", false);
                string? description = Clean(ResolveText(key?.GetValue("Description") as string));
                return description == null ? null : new SystemItemInfo(description, null);
            }
            catch
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ startup programs

        public static SystemItemInfo? GetExecutableInfo(string command)
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                string? path = ExtractExecutablePath(command);
                if (path == null) return null;
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) path = ResolveShortcut(path);
                if (path == null || !File.Exists(path)) return null;

                var info = FileVersionInfo.GetVersionInfo(path);
                string? description = Clean(info.FileDescription);
                string? company = Clean(info.CompanyName);
                return description == null && company == null ? null : new SystemItemInfo(description, company);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Executable path from a Run-key command line or a startup-folder file:
        /// <c>"C:\A B\app.exe" --x</c>, <c>C:\A B\app.exe /min</c>, <c>%ProgramFiles%\app.exe</c>, <c>C:\...\x.lnk</c>.
        /// </summary>
        public static string? ExtractExecutablePath(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            string text = Environment.ExpandEnvironmentVariables(command.Trim());

            if (text.StartsWith('"'))
            {
                int end = text.IndexOf('"', 1);
                return end > 1 ? text.Substring(1, end - 1) : null;
            }

            foreach (var ext in new[] { ".exe", ".lnk", ".bat", ".cmd" })
            {
                int idx = text.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
                if (idx > 0) return text.Substring(0, idx + ext.Length);
            }

            int space = text.IndexOf(' ');
            return space > 0 ? text.Substring(0, space) : text;
        }

        private static string? ResolveShortcut(string lnkPath)
        {
            object? shell = null, link = null;
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) return null;
                shell = Activator.CreateInstance(type);
                if (shell == null) return null;
                link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                if (link == null) return null;
                var target = link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string;
                return string.IsNullOrWhiteSpace(target) ? null : target;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.ReleaseComObject(link);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
            }
        }

        // ------------------------------------------------------------------ AppX packages

        public static SystemItemInfo? GetPackageInfo(string packageName, string packageFullName, string installLocation)
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(installLocation)) return null;
            try
            {
                string manifestPath = Path.Combine(installLocation, "AppxManifest.xml");
                if (!File.Exists(manifestPath)) return null;

                var raw = ParseManifest(File.ReadAllText(manifestPath));
                string? Resolve(string? value) =>
                    Clean(ResolveText(ToIndirectResourceString(value, packageName, packageFullName)));

                string? displayName = Resolve(raw.DisplayName);
                string? description = Resolve(raw.Description);
                string? publisher = Resolve(raw.PublisherDisplayName);

                // Many manifests repeat the app name as the description; still better than nothing.
                description ??= displayName;
                return description == null && publisher == null ? null : new SystemItemInfo(description, publisher);
            }
            catch
            {
                return null;
            }
        }

        public readonly record struct ManifestTexts(string? DisplayName, string? Description, string? PublisherDisplayName);

        /// <summary>Raw (possibly ms-resource:) texts from an AppxManifest.xml. Namespaces are ignored.</summary>
        public static ManifestTexts ParseManifest(string xml)
        {
            var doc = XDocument.Parse(xml);
            string? Element(string parent, string name) =>
                doc.Descendants().FirstOrDefault(e => e.Name.LocalName == parent)?
                   .Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

            var visual = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            string? visualDescription = visual?.Attribute("Description")?.Value;

            return new ManifestTexts(
                Element("Properties", "DisplayName"),
                string.IsNullOrWhiteSpace(visualDescription) ? Element("Properties", "Description") : visualDescription,
                Element("Properties", "PublisherDisplayName"));
        }

        /// <summary>
        /// Turns a manifest value into something SHLoadIndirectString can resolve. Plain text is
        /// returned unchanged; <c>ms-resource:</c> references become <c>@{PackageFullName? ms-resource://...}</c>.
        /// </summary>
        public static string? ToIndirectResourceString(string? value, string packageName, string packageFullName)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            const string prefix = "ms-resource:";
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return value;

            string rest = value.Substring(prefix.Length);
            string uri = rest.StartsWith("//") ? value
                : rest.StartsWith("/") ? $"ms-resource://{packageName}{rest}"
                : rest.Contains('/') ? $"ms-resource://{packageName}/{rest}"
                : $"ms-resource://{packageName}/Resources/{rest}";
            return $"@{{{packageFullName}? {uri}}}";
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Resolves "@dll,-id" and "@{package? ms-resource...}" strings; plain text passes through.</summary>
        private static string? ResolveText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !value.StartsWith('@')) return value;
            return IndirectCache.GetOrAdd(value, v =>
            {
                try
                {
                    var buffer = new StringBuilder(1024);
                    return SHLoadIndirectString(v, buffer, buffer.Capacity, IntPtr.Zero) == 0 ? buffer.ToString() : null;
                }
                catch
                {
                    return null;
                }
            });
        }

        private static string? Clean(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            // Unresolved resource references are not user-facing text.
            if (text.StartsWith('@') || text.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return null;
            return text;
        }
    }
}
