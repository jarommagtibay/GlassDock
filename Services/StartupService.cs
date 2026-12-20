using GlassDock.Core;
using Microsoft.Win32;

namespace GlassDock.Services;

/// <summary>
/// Manages "Start with Windows" via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "GlassDock";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not check Windows startup registry entry: {ex.Message}");
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(AppValueName, $"\"{exePath}\"");
                    Logger.Info($"Enabled Launch at Startup ({exePath}).");
                }
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
                Logger.Info("Disabled Launch at Startup.");
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed updating Windows startup registry entry.", ex);
        }
    }
}
