using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Veloce.Core.Logging;
using Veloce.Native;

namespace Veloce.App;

internal sealed class GlobalHotkeyManager : IDisposable
{
    public const string DefaultCaptureHotkeyLabel = "Ctrl+Shift+F10";
    private const int CaptureHotkeyId = 0x5643;

    private HwndSource? _source;
    private bool _disposed;

    public bool IsRegistered { get; private set; }
    public event Action? CaptureHotkeyPressed;

    public GlobalHotkeyManager()
    {
        var parameters = new HwndSourceParameters("Veloce.GlobalHotkeyHost")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE: survives main window close to tray
            Width = 0,
            Height = 0
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    public bool SetEnabled(bool enabled)
    {
        if (_disposed || _source == null || _source.Handle == IntPtr.Zero)
            return false;

        if (!enabled)
        {
            Unregister();
            return false;
        }

        if (IsRegistered)
            return true;

        bool registered = NativeMethods.RegisterHotKey(
            _source.Handle,
            CaptureHotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_NOREPEAT,
            NativeMethods.VK_F10);

        IsRegistered = registered;
        if (!registered)
        {
            int err = Marshal.GetLastWin32Error();
            Logger.Warning($"Global capture hotkey ({DefaultCaptureHotkeyLabel}) registration failed (Win32={err}).", "Hotkey");
        }
        return registered;
    }

    private void Unregister()
    {
        if (!IsRegistered || _source == null || _source.Handle == IntPtr.Zero)
        {
            IsRegistered = false;
            return;
        }
        NativeMethods.UnregisterHotKey(_source.Handle, CaptureHotkeyId);
        IsRegistered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == CaptureHotkeyId)
        {
            handled = true;
            try { CaptureHotkeyPressed?.Invoke(); }
            catch (Exception ex) { Logger.Error($"Capture hotkey handler failed: {ex.Message}", "Hotkey"); }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
        if (_source != null)
        {
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }
    }
}
