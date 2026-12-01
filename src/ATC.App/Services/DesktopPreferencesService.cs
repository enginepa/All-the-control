using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace ATC.App.Services;

/// <summary>
/// Helpers for desktop integration: per-user Windows startup registry key and Explorer folder launching.
/// Registry writes can be disabled via <see cref="AllowRegistryWrites"/> during automated test runs.
/// </summary>
public static class DesktopPreferencesService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "AllTheControl";

    public static bool AllowRegistryWrites { get; set; } = true;

    public static bool TrySetLaunchAtStartup(bool enabled, bool startMinimized, out string? error)
    {
        error = null;
        if (!AllowRegistryWrites)
        {
            return true;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                error = "Unable to open HKCU Run registry key.";
                return false;
            }

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    error = "Unable to resolve current executable path.";
                    return false;
                }
                var cmd = startMinimized ? $"\"{exePath}\" --minimized" : $"\"{exePath}\"";
                key.SetValue(AppValueName, cmd, RegistryValueKind.String);
            }
            else
            {
                if (key.GetValue(AppValueName) is not null)
                {
                    key.DeleteValue(AppValueName, throwOnMissingValue: false);
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool OpenDirectoryInExplorer(string path, out string? error)
    {
        error = null;
        try
        {
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(full);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{full}\"",
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
