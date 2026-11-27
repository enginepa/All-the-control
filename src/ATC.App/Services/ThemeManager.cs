using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ATC.Core.Storage;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ATC.App.Services;

public sealed record ThemeDescriptor(string Id, string DisplayName, bool IsDark);

/// <summary>
/// Manages genuine Windows 11 WinUI 3 Light / Dark appearance with Mica backdrop via WPF-UI.
/// Updates Application-level resources globally without injecting stale per-window dictionaries.
/// </summary>
public sealed class ThemeManager
{
    public const string DarkThemeId = "WinUI3Dark";
    public const string LightThemeId = "WinUI3Light";

    private readonly AtcDatabase? _db;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public string ActiveThemeId { get; private set; } = DarkThemeId;
    public bool IsDark => !string.Equals(ActiveThemeId, LightThemeId, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ThemeDescriptor> AvailableThemes { get; } =
    [
        new(DarkThemeId, "WinUI 3 深色 (Mica)", IsDark: true),
        new(LightThemeId, "WinUI 3 浅色 (Mica)", IsDark: false),
    ];

    public ThemeManager(string _unusedThemesDirectory = "", AtcDatabase? db = null)
    {
        _db = db;
    }

    public string GetSavedOrDefaultThemeId()
    {
        var saved = _db?.GetSetting("ui_theme");
        if (string.Equals(saved, LightThemeId, StringComparison.OrdinalIgnoreCase))
        {
            return LightThemeId;
        }
        return DarkThemeId;
    }

    public bool ApplyTheme(string themeId, Window? targetWindow = null, bool persist = true)
    {
        bool dark = !string.Equals(themeId, LightThemeId, StringComparison.OrdinalIgnoreCase);
        ActiveThemeId = dark ? DarkThemeId : LightThemeId;

        if (System.Windows.Application.Current is { } app)
        {
            var appTheme = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
            try
            {
                ApplicationThemeManager.Apply(appTheme, WindowBackdropType.Mica, updateAccent: true);
            }
            catch (System.Security.SecurityException)
            {
                ApplicationThemeManager.Apply(appTheme, WindowBackdropType.Mica, updateAccent: false);
            }

            foreach (Window openWin in app.Windows)
            {
                ApplyWindowBackdropAndTitlebar(openWin, dark);
            }
        }

        if (targetWindow is not null)
        {
            ApplyWindowBackdropAndTitlebar(targetWindow, dark);
        }

        if (persist)
        {
            _db?.SetSetting("ui_theme", ActiveThemeId);
        }

        return true;
    }

    private static void ApplyWindowBackdropAndTitlebar(Window window, bool dark)
    {
        if (window is FluentWindow fw && fw.IsLoaded)
        {
            try
            {
                WindowBackdrop.ApplyBackdrop(fw, fw.WindowBackdropType);
            }
            catch { }
        }
        ApplyWindowTitlebarTheme(window, dark);
    }

    public static void ApplyWindowTitlebarTheme(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int val = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref val, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, 19, ref val, sizeof(int));
            }
        }
        catch
        {
            // Ignore on unsupported DWM hosts.
        }
    }
}
