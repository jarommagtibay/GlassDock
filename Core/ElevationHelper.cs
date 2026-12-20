using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using GlassDock.Services;

namespace GlassDock.Core;

/// <summary>
/// Detects process elevation and Windows Mandatory Integrity Level via OpenProcessToken/GetTokenInformation,
/// and optionally manages an elevated logon Scheduled Task for GlassDock (off by default).
/// </summary>
internal static class ElevationHelper
{
    public const string ScheduledTaskName = "GlassDockElevated";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (bool IsElevated, string IntegrityLevel)> PidElevationCache = new();

    private static readonly Lazy<bool> CurrentElevated = new(() =>
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    });

    public static bool IsCurrentProcessElevated => CurrentElevated.Value;

    public static (bool IsElevated, string IntegrityLevel) InspectWindowElevation(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return (false, "Unknown");
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == 0 ? (false, "Unknown") : InspectProcessElevation(pid);
    }

    /// <summary>
    /// Checks whether a target process is elevated (TokenElevation) and resolves its integrity level.
    /// If OpenProcess or OpenProcessToken is denied by UIPI/access control, treats the process as elevated.
    /// </summary>
    public static (bool IsElevated, string IntegrityLevel) InspectProcessElevation(uint pid)
    {
        if (pid == 0) return (false, "Unknown");
        if (PidElevationCache.TryGetValue(pid, out var cached)) return cached;

        if (PidElevationCache.Count > 256) PidElevationCache.Clear();
        var result = InspectProcessElevationUncached(pid);
        PidElevationCache[pid] = result;
        return result;
    }

    private static (bool IsElevated, string IntegrityLevel) InspectProcessElevationUncached(uint pid)
    {

        IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return err == 5 // ERROR_ACCESS_DENIED
                ? (true, "High/Protected (Access Denied)")
                : (false, $"Unknown (err={err})");
        }

        IntPtr hToken = IntPtr.Zero;
        try
        {
            if (!NativeMethods.OpenProcessToken(hProc, NativeMethods.TOKEN_QUERY, out hToken))
            {
                int err = Marshal.GetLastWin32Error();
                return err == 5
                    ? (true, "High/Elevated (Token Denied)")
                    : (false, $"Unknown (token err={err})");
            }

            bool isElevated = false;
            int elevSize = Marshal.SizeOf<NativeMethods.TOKEN_ELEVATION>();
            IntPtr elevBuf = Marshal.AllocHGlobal(elevSize);
            try
            {
                if (NativeMethods.GetTokenInformation(hToken, NativeMethods.TokenElevation, elevBuf, elevSize, out _))
                {
                    var elev = Marshal.PtrToStructure<NativeMethods.TOKEN_ELEVATION>(elevBuf);
                    isElevated = elev.TokenIsElevated != 0;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(elevBuf);
            }

            string integrity = ReadIntegrityLevel(hToken);
            if (!isElevated && integrity.StartsWith("High", StringComparison.Ordinal))
            {
                isElevated = true;
            }

            return (isElevated, isElevated ? $"{integrity} (Elevated)" : integrity);
        }
        finally
        {
            if (hToken != IntPtr.Zero) NativeMethods.CloseHandle(hToken);
            NativeMethods.CloseHandle(hProc);
        }
    }

    private static string ReadIntegrityLevel(IntPtr hToken)
    {
        NativeMethods.GetTokenInformation(hToken, NativeMethods.TokenIntegrityLevel, IntPtr.Zero, 0, out int needed);
        if (needed <= 0) return "Medium";

        IntPtr buf = Marshal.AllocHGlobal(needed);
        try
        {
            if (!NativeMethods.GetTokenInformation(hToken, NativeMethods.TokenIntegrityLevel, buf, needed, out _))
            {
                return "Unknown";
            }

            var tml = Marshal.PtrToStructure<NativeMethods.TOKEN_MANDATORY_LABEL>(buf);
            IntPtr sid = tml.Label.Sid;
            if (sid == IntPtr.Zero) return "Unknown";

            IntPtr countPtr = NativeMethods.GetSidSubAuthorityCount(sid);
            if (countPtr == IntPtr.Zero) return "Unknown";
            byte subCount = Marshal.ReadByte(countPtr);
            if (subCount == 0) return "Unknown";

            IntPtr ridPtr = NativeMethods.GetSidSubAuthority(sid, (uint)(subCount - 1));
            uint rid = (uint)Marshal.ReadInt32(ridPtr);

            return rid switch
            {
                < 0x1000 => "Untrusted",
                < 0x2000 => "Low",
                < 0x3000 => "Medium",
                < 0x4000 => "High",
                _ => "System"
            };
        }
        catch
        {
            return "Unknown";
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    public static bool IsElevatedScheduledTaskEnabled()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{ScheduledTaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p is null) return false;
            p.WaitForExit(2000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Creates or deletes an elevated logon Scheduled Task (RL HIGHEST) via UAC-prompted schtasks.exe.
    /// Returns true on success.
    /// </summary>
    public static bool SetElevatedScheduledTask(bool enable)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (enable && string.IsNullOrWhiteSpace(exePath)) return false;

            string args = enable
                ? $"/Create /TN \"{ScheduledTaskName}\" /TR \"\\\"{exePath}\\\"\" /SC ONLOGON /RL HIGHEST /F"
                : $"/Delete /TN \"{ScheduledTaskName}\" /F";

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (proc is null) return false;
            proc.WaitForExit(15000);
            if (proc.ExitCode == 0)
            {
                Logger.Info(enable
                    ? "Enabled elevated logon scheduled task for GlassDock."
                    : "Removed elevated logon scheduled task for GlassDock.");
                return true;
            }

            Logger.Warn($"schtasks.exe exited with code {proc.ExitCode}.");
            SettingsService.ShowQuietToast("Could not update scheduled task");
            return false;
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            Logger.Info("User cancelled UAC prompt for elevated scheduled task.");
            SettingsService.ShowQuietToast("Cancelled");
            return false;
        }
        catch (Exception ex)
        {
            Logger.Error("Failed updating elevated scheduled task.", ex);
            SettingsService.ShowQuietToast($"Failed: {ex.Message}");
            return false;
        }
    }
}
