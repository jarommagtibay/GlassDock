using System.Runtime.InteropServices;
using GlassDock.Models;

namespace GlassDock.Core;

/// <summary>
/// Manages Win32 AppBar screen-space reservation via SHAppBarMessage.
/// Tracks all active registrations statically so crash/exit handlers always
/// unregister AppBars and restore the Windows desktop work area cleanly.
/// </summary>
public sealed class AppBarHelper : IDisposable
{
    private static readonly object RegistryLock = new();
    private static readonly HashSet<IntPtr> RegisteredHandles = [];

    private IntPtr _hwnd;
    private bool _isRegistered;
    private bool _disposed;

    public uint CallbackMessageId { get; }

    public bool IsRegistered => _isRegistered;

    public AppBarHelper()
    {
        CallbackMessageId = NativeMethods.RegisterWindowMessage("GlassDock.AppBarCallback.v1");
    }

    internal void RegisterOrUpdate(IntPtr hwnd, DockPosition position, NativeMethods.RECT monitorBoundsPx, int reservedThicknessPx)
    {
        if (_disposed || hwnd == IntPtr.Zero || reservedThicknessPx <= 0) return;

        try
        {
            _hwnd = hwnd;

            if (!_isRegistered)
            {
                var newData = CreateData(hwnd);
                UIntPtr result = NativeMethods.SHAppBarMessage(NativeMethods.ABM_NEW, ref newData);
                if (result == UIntPtr.Zero)
                {
                    Logger.Warn("SHAppBarMessage(ABM_NEW) returned 0; AppBar registration skipped.");
                    return;
                }

                _isRegistered = true;
                lock (RegistryLock) RegisteredHandles.Add(hwnd);
            }

            var abd = CreateData(hwnd);
            abd.uEdge = position switch
            {
                DockPosition.Left => NativeMethods.ABE_LEFT,
                DockPosition.Right => NativeMethods.ABE_RIGHT,
                _ => NativeMethods.ABE_BOTTOM
            };

            abd.rc = monitorBoundsPx;
            switch (position)
            {
                case DockPosition.Left:
                    abd.rc.Right = abd.rc.Left + reservedThicknessPx;
                    break;
                case DockPosition.Right:
                    abd.rc.Left = abd.rc.Right - reservedThicknessPx;
                    break;
                default:
                    abd.rc.Top = abd.rc.Bottom - reservedThicknessPx;
                    break;
            }

            NativeMethods.SHAppBarMessage(NativeMethods.ABM_QUERYPOS, ref abd);

            // Account for any hidden native taskbar AppBar reservation so maximized windows
            // stop right above the floating dock without double-stacking a 48px dead gap.
            switch (position)
            {
                case DockPosition.Left:
                {
                    int alreadyReserved = Math.Max(0, abd.rc.Left - monitorBoundsPx.Left);
                    int delta = Math.Max(0, reservedThicknessPx - alreadyReserved);
                    abd.rc.Right = abd.rc.Left + delta;
                    break;
                }
                case DockPosition.Right:
                {
                    int alreadyReserved = Math.Max(0, monitorBoundsPx.Right - abd.rc.Right);
                    int delta = Math.Max(0, reservedThicknessPx - alreadyReserved);
                    abd.rc.Left = abd.rc.Right - delta;
                    break;
                }
                default:
                {
                    int alreadyReserved = Math.Max(0, monitorBoundsPx.Bottom - abd.rc.Bottom);
                    int delta = Math.Max(0, reservedThicknessPx - alreadyReserved);
                    abd.rc.Top = abd.rc.Bottom - delta;
                    break;
                }
            }

            NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETPOS, ref abd);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to register or update AppBar reservation.", ex);
        }
    }

    public void Unregister()
    {
        if (!_isRegistered || _hwnd == IntPtr.Zero) return;

        try
        {
            var abd = CreateData(_hwnd);
            NativeMethods.SHAppBarMessage(NativeMethods.ABM_REMOVE, ref abd);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to unregister AppBar.", ex);
        }
        finally
        {
            lock (RegistryLock) RegisteredHandles.Remove(_hwnd);
            _isRegistered = false;
        }
    }

    /// <summary>
    /// Emergency static cleanup called during AppDomain exit/crash.
    /// </summary>
    public static void UnregisterAll()
    {
        List<IntPtr> snapshot;
        lock (RegistryLock)
        {
            snapshot = [.. RegisteredHandles];
            RegisteredHandles.Clear();
        }

        foreach (var hwnd in snapshot)
        {
            try
            {
                var abd = new NativeMethods.APPBARDATA
                {
                    cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>(),
                    hWnd = hwnd
                };
                NativeMethods.SHAppBarMessage(NativeMethods.ABM_REMOVE, ref abd);
            }
            catch
            {
                // Best-effort emergency restore.
            }
        }
    }

    private NativeMethods.APPBARDATA CreateData(IntPtr hwnd) => new()
    {
        cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>(),
        hWnd = hwnd,
        uCallbackMessage = CallbackMessageId
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
    }
}
