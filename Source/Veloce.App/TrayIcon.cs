using System.ComponentModel;
using System.Runtime.InteropServices;
using Veloce.Core.Localization;
using Veloce.Core.Logging;

namespace Veloce.App;

internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8001;
    private const uint IconId = 1, AddIcon = 0, ModifyIcon = 1, DeleteIcon = 2, SetVersion = 4, InfoFlag = 0x10, InfoIconFlag = 1, OpenCommand = 1, HideCommand = 2, ExitCommand = 3;
    private const string TrayWindowClass = "Veloce.TrayIcon";
    private readonly IntPtr _module = GetModuleHandle(null);
    private readonly WindowProcedure _windowProcedure;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Action _open, _hide, _exit;
    private readonly Func<bool> _isVisible;
    private IntPtr _window;
    private IconData _data;
    private bool _disposed;

    public TrayIcon(Action open, Action hide, Action exit, Func<bool> isVisible)
    {
        (_open, _hide, _exit, _isVisible, _windowProcedure) = (open, hide, exit, isVisible, HandleMessage);
        var windowClass = new WindowClass { Name = TrayWindowClass, Instance = _module, Procedure = _windowProcedure };
        if (RegisterClass(ref windowClass) == 0) throw new Win32Exception();
        try
        {
            // Hidden top-level windows receive Explorer broadcasts, unlike a message-only window.
            _window = CreateWindowEx(0x80, TrayWindowClass, "Veloce notification icon", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, _module, IntPtr.Zero);
            if (_window == IntPtr.Zero) throw new Win32Exception();
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || ExtractIconEx(exePath, 0, IntPtr.Zero, out var icon, 1) != 1 || icon == IntPtr.Zero)
                throw new InvalidOperationException("Could not load the Veloce executable icon.");
            _data = new IconData
            {
                Size = (uint)Marshal.SizeOf<IconData>(), Window = _window, Id = IconId,
                Flags = 0x87, Callback = CallbackMessage, Icon = icon, Tooltip = "Veloce", Version = 4,
                Info = string.Empty, InfoTitle = string.Empty
            };
            if (!RegisterIcon()) throw new InvalidOperationException("Windows could not add the Veloce notification icon.");
        }
        catch { Dispose(); throw; }
    }

    private bool RegisterIcon() => ShellNotifyIcon(AddIcon, ref _data) && ShellNotifyIcon(SetVersion, ref _data);

    public void ShowNotification(string title, string message) { if (!_disposed && _data.Icon != IntPtr.Zero && !string.IsNullOrWhiteSpace(message)) { var balloon = _data with { Flags = _data.Flags | InfoFlag, InfoFlags = InfoIconFlag, InfoTitle = TrimForNotify(title, 63), Info = TrimForNotify(message, 255) }; ShellNotifyIcon(ModifyIcon, ref balloon); } }
    public void SetTooltip(string? tooltip)
    {
        if (_disposed || _data.Icon == IntPtr.Zero) return;
        string normalized = TrimForNotify(string.IsNullOrWhiteSpace(tooltip) ? "Veloce" : tooltip, 127);
        if (string.Equals(_data.Tooltip, normalized, StringComparison.Ordinal)) return;
        _data.Tooltip = normalized;
        ShellNotifyIcon(ModifyIcon, ref _data);
    }
    internal static string TrimForNotify(string? text, int maxLen) => string.IsNullOrWhiteSpace(text) || maxLen <= 0 ? string.Empty : text.Trim() is var s && s.Length <= maxLen ? s : maxLen == 1 ? s[..1] : s[..(maxLen - 1)] + "…";

    private IntPtr HandleMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam)
    {
        if (message == _taskbarCreated && message != 0)
        {
            if (!_disposed && _data.Icon != IntPtr.Zero) RegisterIcon();
            return IntPtr.Zero;
        }
        if (message == CallbackMessage && (uint)(lParam.ToInt64() & 0xFFFF0000) >> 16 == IconId)
        {
            int notif = (int)(lParam.ToInt64() & 0xFFFF);
            try
            {
                if (notif is 0x400 or 0x401 or 0x203) _open();
                else if (notif == 0x7B) ShowMenu((short)wParam.ToInt64(), (short)(wParam.ToInt64() >> 16));
            }
            catch (Exception ex) { Logger.Error(ex.Message, "TrayIcon"); }
            return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        uint selected;
        try
        {
            var loc = LocalizationManager.Instance;
            AppendMenu(menu, 0, OpenCommand, loc["Tray_Open"]);
            AppendMenu(menu, _isVisible() ? 0u : 1u, HideCommand, loc["Tray_Hide"]);
            AppendMenu(menu, 0, ExitCommand, loc["Tray_Exit"]);
            SetForegroundWindow(_window);
            selected = TrackPopupMenuEx(menu, 0x102, x, y, _window, IntPtr.Zero);
            PostMessage(_window, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally { DestroyMenu(menu); }
        switch (selected) { case OpenCommand: _open(); break; case HideCommand: _hide(); break; case ExitCommand: _exit(); break; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_data.Icon != IntPtr.Zero) { ShellNotifyIcon(DeleteIcon, ref _data); DestroyIcon(_data.Icon); _data.Icon = IntPtr.Zero; }
        if (_window != IntPtr.Zero) { DestroyWindow(_window); _window = IntPtr.Zero; }
        UnregisterClass(TrayWindowClass, _module);
        GC.KeepAlive(_windowProcedure);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProcedure(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass { public uint Style; public WindowProcedure Procedure; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background; public string? MenuName; public string Name; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size; public IntPtr Window; public uint Id, Flags, Callback; public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tooltip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid Guid; public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShellNotifyIcon(uint message, ref IconData data);
    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string file, int index, IntPtr largeIcon, out IntPtr smallIcon, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string message);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? module);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string className, IntPtr instance);
}
