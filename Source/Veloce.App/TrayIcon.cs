using System.Runtime.InteropServices;
using System.Windows.Interop;
using Veloce.Core.Localization;

namespace Veloce.App;

internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8001;
    private const uint IconId = 1;
    private const uint AddIcon = 0, DeleteIcon = 2, SetVersion = 4;
    private const uint OpenCommand = 1, HideCommand = 2, ExitCommand = 3;
    private readonly HwndSource _window;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Action _open;
    private readonly Action _hide;
    private readonly Action _exit;
    private readonly Func<bool> _isVisible;
    private IconData _data;

    public TrayIcon(Action open, Action hide, Action exit, Func<bool> isVisible)
    {
        _open = open;
        _hide = hide;
        _exit = exit;
        _isVisible = isVisible;
        _window = new HwndSource(new HwndSourceParameters("Veloce notification icon")
        {
            WindowStyle = unchecked((int)0x80000000), // hidden top-level WS_POPUP receives Explorer broadcasts
            ExtendedWindowStyle = 0x80 // WS_EX_TOOLWINDOW
        });
        try
        {
            if (ExtractIconEx(Environment.ProcessPath!, 0, IntPtr.Zero, out var icon, 1) != 1 || icon == IntPtr.Zero)
                throw new InvalidOperationException("Could not load the Veloce executable icon.");
            _data = new IconData
            {
                Size = (uint)Marshal.SizeOf<IconData>(), Window = _window.Handle, Id = IconId,
                Flags = 0x87, // NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP
                Callback = CallbackMessage, Icon = icon, Tooltip = "Veloce", Version = 4,
                Info = string.Empty, InfoTitle = string.Empty
            };
            _window.AddHook(HandleMessage);
            if (!RegisterIcon()) throw new InvalidOperationException("Windows could not add the Veloce notification icon.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private bool RegisterIcon()
    {
        if (!ShellNotifyIcon(AddIcon, ref _data)) return false;
        return ShellNotifyIcon(SetVersion, ref _data);
    }

    private IntPtr HandleMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == _taskbarCreated && message != 0)
        {
            RegisterIcon();
        }
        else if (message == CallbackMessage && (uint)(lParam.ToInt64() & 0xFFFF0000) >> 16 == IconId)
        {
            int notification = (int)(lParam.ToInt64() & 0xFFFF);
            if (notification is 0x400 or 0x401 or 0x203) _open(); // NIN_SELECT, NIN_KEYSELECT, WM_LBUTTONDBLCLK
            else if (notification == 0x7B) ShowMenu((short)wParam.ToInt64(), (short)(wParam.ToInt64() >> 16));
            handled = true;
        }
        return IntPtr.Zero;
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
            SetForegroundWindow(_window.Handle);
            selected = TrackPopupMenuEx(menu, 0x102, x, y, _window.Handle, IntPtr.Zero); // TPM_RETURNCMD | TPM_RIGHTBUTTON
            PostMessage(_window.Handle, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally { DestroyMenu(menu); }

        switch (selected)
        {
            case OpenCommand: _open(); break;
            case HideCommand: _hide(); break;
            case ExitCommand: _exit(); break;
        }
    }

    public void Dispose()
    {
        if (_data.Icon != IntPtr.Zero)
        {
            ShellNotifyIcon(DeleteIcon, ref _data);
            DestroyIcon(_data.Icon);
            _data.Icon = IntPtr.Zero;
        }
        _window.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id, Flags, Callback;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tooltip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint message, ref IconData data);

    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr largeIcon, out IntPtr smallIcon, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
