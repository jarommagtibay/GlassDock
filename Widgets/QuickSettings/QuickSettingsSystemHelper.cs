using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using GlassDock.Core;

namespace GlassDock.Widgets.QuickSettings;

/// <summary>
/// Safe Win32/COM helper for Core Audio master volume, WMI monitor brightness (async),
/// Wi-Fi & Bluetooth status, and battery power status — zero third-party packages.
/// </summary>
internal static class QuickSettingsSystemHelper
{
    #region Core Audio COM (Volume & Mute)

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    private enum EDataFlow { eRender = 0 }
    private enum ERole { eMultimedia = 1 }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(in Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, in Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, in Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, in Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, in Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, in Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    public static (int VolumePercent, bool IsMuted, bool Available) GetMasterVolume()
    {
        return WithEndpointVolume(vol =>
        {
            vol.GetMasterVolumeLevelScalar(out float level);
            vol.GetMute(out bool muted);
            return ((int)Math.Round(Math.Clamp(level, 0f, 1f) * 100f), muted, true);
        }, (50, false, false));
    }

    public static void SetMasterVolume(int percent)
    {
        float scalar = Math.Clamp(percent / 100f, 0f, 1f);
        WithEndpointVolume(vol =>
        {
            Guid ctx = Guid.Empty;
            vol.SetMasterVolumeLevelScalar(scalar, in ctx);
            if (percent > 0) vol.SetMute(false, in ctx);
            return true;
        }, false);
    }

    public static bool ToggleMute()
    {
        return WithEndpointVolume(vol =>
        {
            vol.GetMute(out bool muted);
            Guid ctx = Guid.Empty;
            vol.SetMute(!muted, in ctx);
            return !muted;
        }, false);
    }

    private static T WithEndpointVolume<T>(Func<IAudioEndpointVolume, T> action, T fallback)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? volObj = null;

        try
        {
            var type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (type is null) return fallback;

            enumerator = Activator.CreateInstance(type) as IMMDeviceEnumerator;
            if (enumerator is null) return fallback;

            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device) != 0 || device is null)
            {
                return fallback;
            }

            const uint CLSCTX_ALL = 23;
            if (device.Activate(in IID_IAudioEndpointVolume, CLSCTX_ALL, IntPtr.Zero, out volObj) != 0
                || volObj is not IAudioEndpointVolume endpointVolume)
            {
                return fallback;
            }

            return action(endpointVolume);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Core Audio volume query failed: {ex.Message}");
            return fallback;
        }
        finally
        {
            if (volObj is not null) Marshal.ReleaseComObject(volObj);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    #endregion

    #region Battery (GetSystemPowerStatus)

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    public static (bool HasBattery, int Percent, bool IsCharging) GetBatteryStatus()
    {
        try
        {
            if (GetSystemPowerStatus(out var s))
            {
                bool noBattery = (s.BatteryFlag & 128) != 0 || s.BatteryLifePercent > 100;
                if (noBattery) return (false, 100, true);
                return (true, s.BatteryLifePercent, s.ACLineStatus == 1);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Battery status check failed: {ex.Message}");
        }

        return (false, 100, true);
    }

    #endregion

    #region Wi-Fi & Bluetooth Status

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_FIND_RADIO_PARAMS
    {
        public uint dwSize;
    }

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS pbtfrp, out IntPtr phRadio);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindRadioClose(IntPtr hFind);

    public static (bool Connected, string Label) GetNetworkStatus()
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            var wifi = interfaces.FirstOrDefault(n =>
                n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                && n.OperationalStatus == OperationalStatus.Up);

            if (wifi is not null)
            {
                return (true, $"Wi-Fi · {wifi.Name}");
            }

            var eth = interfaces.FirstOrDefault(n =>
                n.NetworkInterfaceType == NetworkInterfaceType.Ethernet
                && n.OperationalStatus == OperationalStatus.Up);

            if (eth is not null)
            {
                return (true, "Ethernet Connected");
            }

            bool hasWifiAdapter = interfaces.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
            return (false, hasWifiAdapter ? "Wi-Fi Disconnected" : "No Network");
        }
        catch
        {
            return (false, "Network Unavailable");
        }
    }

    public static (bool Available, string Label) GetBluetoothStatus()
    {
        try
        {
            var p = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
            IntPtr hFind = BluetoothFindFirstRadio(ref p, out IntPtr hRadio);
            if (hFind != IntPtr.Zero)
            {
                if (hRadio != IntPtr.Zero) NativeMethods.CloseHandle(hRadio);
                BluetoothFindRadioClose(hFind);
                return (true, "Bluetooth On");
            }

            return (false, "Bluetooth Off");
        }
        catch
        {
            return (false, "Bluetooth Unavailable");
        }
    }

    #endregion

    #region Brightness (Async WMI via PowerShell CIM — gracefully hidden if unsupported)

    public static async Task<int?> GetBrightnessAsync()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"(Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightness -ErrorAction SilentlyContinue | Select-Object -First 1).CurrentBrightness\"",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return null;

            string output = await proc.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            await proc.WaitForExitAsync().ConfigureAwait(false);

            if (int.TryParse(output.Trim(), out int val))
            {
                return Math.Clamp(val, 0, 100);
            }
        }
        catch
        {
            // Desktop monitors without WMI brightness simply return null (slider hidden).
        }

        return null;
    }

    public static Task SetBrightnessAsync(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        return Task.Run(async () =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"(Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightnessMethods -ErrorAction SilentlyContinue | Select-Object -First 1) | Invoke-CimMethod -MethodName WmiSetBrightness -Arguments @{{Timeout=1;Brightness={clamped}}} | Out-Null\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    await proc.WaitForExitAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"WMI brightness adjustment failed: {ex.Message}");
            }
        });
    }

    #endregion

    public static void OpenWindowsSettings(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not open Windows Settings '{uri}': {ex.Message}");
        }
    }
}
