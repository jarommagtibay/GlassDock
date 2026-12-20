using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace GlassDock.Core;

/// <summary>
/// Pure Win32 system tray icon (Shell_NotifyIconW) with zero Windows.Forms dependency.
/// Right-click shows: Settings, Reload, Exit. Left-click/double-click opens Settings.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint TrayIconId = 1;
    private const uint CmdSettings = 1001;
    private const uint CmdReload = 1002;
    private const uint CmdRestart = 1003;
    private const uint CmdExit = 1004;

    private readonly Action _onOpenSettings;
    private readonly Action _onReload;
    private readonly Action _onRestart;
    private readonly Action _onExit;

    private HwndSource? _messageWindow;
    private bool _added;
    private bool _disposed;

    public TrayIconService(Action onOpenSettings, Action onReload, Action onRestart, Action onExit)
    {
        _onOpenSettings = onOpenSettings;
        _onReload = onReload;
        _onRestart = onRestart;
        _onExit = onExit;

        Initialize();
    }

    private void Initialize()
    {
        try
        {
            var p = new HwndSourceParameters("GlassDock.TrayIcon")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ParentWindow = IntPtr.Zero
            };

            _messageWindow = new HwndSource(p);
            _messageWindow.AddHook(WndProc);

            AddIcon();
        }
        catch (Exception ex) { Logger.Warn(ex.Message); }
    }

    private readonly uint _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string path, int index, IntPtr[]? large, IntPtr[] small, uint count);

    private IntPtr _icon;

    private void AddIcon()
    {
        if (_messageWindow == null || _disposed) return;
        try
        {
            if (_icon == IntPtr.Zero && Environment.ProcessPath is string path)
            {
                var icons = new IntPtr[1];
                if (ExtractIconEx(path, 0, null, icons, 1) == 1) _icon = icons[0];
            }
            IntPtr hIcon = _icon != IntPtr.Zero ? _icon : NativeMethods.LoadIcon(IntPtr.Zero, new IntPtr(32512));

            var data = new NativeMethods.NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
                hWnd = _messageWindow.Handle,
                uID = TrayIconId,
                uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
                uCallbackMessage = NativeMethods.WM_TRAYICON,
                hIcon = hIcon,
                szTip = "GlassDock — Right-click for Settings"
            };

            _added = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref data);
            if (!_added) Logger.Warn("Could not add tray icon.");
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not initialize system tray icon: {ex.Message}");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreated != 0 && msg == _taskbarCreated)
        {
            AddIcon();
            TaskbarHelper.ReapplyIfHidden();
        }
        if (msg == NativeMethods.WM_TRAYICON && !_disposed)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg is NativeMethods.WM_LBUTTONDBLCLK or NativeMethods.WM_LBUTTONUP)
            {
                handled = true;
                _onOpenSettings();
            }
            else if (mouseMsg == NativeMethods.WM_RBUTTONUP)
            {
                handled = true;
                ShowContextMenu(hwnd);
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu(IntPtr hwnd)
    {
        IntPtr menu = NativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, new UIntPtr(CmdSettings), "Settings...");
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, new UIntPtr(CmdReload), "Reload");
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, new UIntPtr(CmdRestart), "Restart");
            NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, new UIntPtr(CmdExit), "Restore Windows taskbar and exit");

            NativeMethods.GetCursorPos(out var pt);
            NativeMethods.SetForegroundWindow(hwnd);

            uint cmd = NativeMethods.TrackPopupMenu(
                menu,
                NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_NONOTIFY,
                pt.X,
                pt.Y,
                0,
                hwnd,
                IntPtr.Zero);

            NativeMethods.PostMessage(hwnd, 0, IntPtr.Zero, IntPtr.Zero);
            switch (cmd)
            {
                case CmdSettings:
                    _onOpenSettings();
                    break;
                case CmdReload:
                    _onReload();
                    break;
                case CmdRestart:
                    _onRestart();
                    break;
                case CmdExit:
                    _onExit();
                    break;
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added && _messageWindow is not null)
        {
            try
            {
                var data = new NativeMethods.NOTIFYICONDATA
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
                    hWnd = _messageWindow.Handle,
                    uID = TrayIconId,
                    szTip = string.Empty
                };
                NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref data);
            }
            catch
            {
                // Ignore shutdown errors.
            }
            _added = false;
        }

        if (_messageWindow is not null)
        {
            if (_icon != IntPtr.Zero) NativeMethods.DestroyIcon(_icon);
            _messageWindow.RemoveHook(WndProc);
            _messageWindow.Dispose();
            _messageWindow = null;
        }
    }
}
