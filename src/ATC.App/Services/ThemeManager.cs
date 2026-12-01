using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ATC.Core.Storage;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ATC.App.Services;

public sealed record ThemeDescriptor(string Id, string DisplayName, bool IsDark);

/// <summary>
/// Manages genuine Windows 11 WinUI 3 Light / Dark appearance, window backdrop materials
/// (Mica / Mica Alt / Acrylic / Solid / Custom Image), and Application-level resources globally.
/// </summary>
public sealed class ThemeManager
{
    public const string DarkThemeId = "WinUI3Dark";
    public const string LightThemeId = "WinUI3Light";

    public const string BackdropMica = "mica";
    public const string BackdropMicaAlt = "mica_alt";
    public const string BackdropAcrylic = "acrylic";
    public const string BackdropSolid = "solid";
    public const string BackdropCustomImage = "custom_image";

    private readonly AtcDatabase? _db;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public string ActiveThemeId { get; private set; } = DarkThemeId;
    public bool IsDark => !string.Equals(ActiveThemeId, LightThemeId, StringComparison.OrdinalIgnoreCase);

    public string BackdropStyle { get; private set; } = BackdropMica;
    public string BackgroundImagePath { get; private set; } = string.Empty;
    public double BackgroundImageOpacity { get; private set; } = 0.35;
    public double BackgroundOverlayDim { get; private set; } = 0.45;

    public event Action<string>? ThemeChanged;
    public event Action? AppearanceChanged;

    public IReadOnlyList<ThemeDescriptor> AvailableThemes { get; } =
    [
        new(DarkThemeId, "WinUI 3 深色 (Mica)", IsDark: true),
        new(LightThemeId, "WinUI 3 浅色 (Mica)", IsDark: false),
    ];

    public ThemeManager(string _unusedThemesDirectory = "", AtcDatabase? db = null)
    {
        _db = db;
        LoadSavedAppearance();
    }

    private void LoadSavedAppearance()
    {
        if (_db is null) return;
        BackdropStyle = NormalizeBackdropStyle(_db.GetSetting("ui_backdrop_style"));
        BackgroundImagePath = _db.GetSetting("ui_bg_image_path") ?? string.Empty;
        if (double.TryParse(_db.GetSetting("ui_bg_image_opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var op))
        {
            BackgroundImageOpacity = Math.Clamp(op, 0.0, 1.0);
        }
        if (double.TryParse(_db.GetSetting("ui_bg_overlay_dim"), NumberStyles.Float, CultureInfo.InvariantCulture, out var dim))
        {
            BackgroundOverlayDim = Math.Clamp(dim, 0.0, 0.9);
        }
    }

    public static string NormalizeBackdropStyle(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        BackdropMicaAlt => BackdropMicaAlt,
        BackdropAcrylic => BackdropAcrylic,
        BackdropSolid => BackdropSolid,
        BackdropCustomImage => BackdropCustomImage,
        _ => BackdropMica,
    };

    public WindowBackdropType GetWpfBackdropType() => BackdropStyle switch
    {
        BackdropMica => WindowBackdropType.Mica,
        BackdropMicaAlt => WindowBackdropType.Tabbed,
        BackdropAcrylic => WindowBackdropType.Acrylic,
        _ => WindowBackdropType.None,
    };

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
        var wpfBackdrop = GetWpfBackdropType();

        if (System.Windows.Application.Current is { } app &&
            app.Dispatcher.Thread.IsAlive &&
            app.Dispatcher.CheckAccess())
        {
            var appTheme = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
            try
            {
                ApplicationThemeManager.Apply(appTheme, wpfBackdrop, updateAccent: true);
            }
            catch (System.Security.SecurityException)
            {
                ApplicationThemeManager.Apply(appTheme, wpfBackdrop, updateAccent: false);
            }

            foreach (Window openWin in app.Windows)
            {
                ApplyWindowBackdropAndTitlebar(openWin, dark, wpfBackdrop);
            }
        }

        if (targetWindow is not null)
        {
            ApplyWindowBackdropAndTitlebar(targetWindow, dark, wpfBackdrop);
        }

        if (persist)
        {
            _db?.SetSetting("ui_theme", ActiveThemeId);
        }

        ThemeChanged?.Invoke(ActiveThemeId);
        AppearanceChanged?.Invoke();
        return true;
    }

    public void ApplyBackdropSettings(
        string backdropStyle,
        string? imagePath = null,
        double? imageOpacity = null,
        double? overlayDim = null,
        bool persist = true)
    {
        BackdropStyle = NormalizeBackdropStyle(backdropStyle);
        if (imagePath is not null)
        {
            BackgroundImagePath = imagePath.Trim();
        }
        if (imageOpacity.HasValue)
        {
            BackgroundImageOpacity = Math.Clamp(imageOpacity.Value, 0.0, 1.0);
        }
        if (overlayDim.HasValue)
        {
            BackgroundOverlayDim = Math.Clamp(overlayDim.Value, 0.0, 0.9);
        }

        if (persist && _db is not null)
        {
            _db.SetSetting("ui_backdrop_style", BackdropStyle);
            _db.SetSetting("ui_bg_image_path", BackgroundImagePath);
            _db.SetSetting("ui_bg_image_opacity", BackgroundImageOpacity.ToString("0.###", CultureInfo.InvariantCulture));
            _db.SetSetting("ui_bg_overlay_dim", BackgroundOverlayDim.ToString("0.###", CultureInfo.InvariantCulture));
        }

        var wpfBackdrop = GetWpfBackdropType();
        if (System.Windows.Application.Current is { } app &&
            app.Dispatcher.Thread.IsAlive &&
            app.Dispatcher.CheckAccess())
        {
            foreach (Window openWin in app.Windows)
            {
                ApplyWindowBackdropAndTitlebar(openWin, IsDark, wpfBackdrop);
            }
        }

        AppearanceChanged?.Invoke();
    }

    public void ApplyWindowBackdrop(Window window) =>
        ApplyWindowBackdropAndTitlebar(window, IsDark, GetWpfBackdropType());

    private void ApplyWindowBackdropAndTitlebar(Window window, bool dark, WindowBackdropType backdropType)
    {
        if (window is FluentWindow fw)
        {
            fw.WindowBackdropType = backdropType;
            if (backdropType == WindowBackdropType.None)
            {
                try { WindowBackdrop.RemoveBackdrop(fw); } catch { }
                var solidColor = dark
                    ? System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20)
                    : System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3);
                fw.Background = new SolidColorBrush(solidColor);
            }
            else if (fw.IsLoaded)
            {
                try { WindowBackdrop.ApplyBackdrop(fw, backdropType); } catch { }
            }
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
