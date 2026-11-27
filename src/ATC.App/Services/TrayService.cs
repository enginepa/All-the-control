using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ATC.App.ViewModels;
using ATC.App.Views;
using ATC.Core;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace ATC.App.Services;

/// <summary>
/// Windows 11 system tray service backed by WinForms NotifyIcon + ContextMenuStrip
/// and a multi-resolution embedded icon resource (Assets/atc.ico). Rebuilds the MainWindow
/// on demand from the UI dispatcher and tears down window visuals cleanly on close.
/// </summary>
public sealed class TrayService : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly AtcEngine _engine;
    private readonly ThemeManager _themeManager;
    private readonly LocalizationService _localization;
    private readonly Action _exitApplication;
    private readonly string? _logsDirectory;

    private readonly Drawing.Icon _trayIcon;
    private readonly bool _ownsIcon;
    private readonly WinForms.ContextMenuStrip _contextMenu;
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Drawing.Font _regularMenuFont;
    private readonly Drawing.Font _boldMenuFont;
    private DispatcherTimer? _retryTimer;
    private int _retryAttempts;

    private MainWindow? _window;
    private MainViewModel? _viewModel;
    private bool _shownTrayHintOnce;
    private DateTime _lastActivateUtc = DateTime.MinValue;
    private bool _disposed;

    public bool IconLoaded { get; private set; }
    public bool IsRegistered { get; private set; }
    public string? LastError { get; private set; }

    public TrayService(
        AtcEngine engine,
        ThemeManager themeManager,
        LocalizationService localization,
        Action exitApplication,
        string? logsDirectory = null)
    {
        _engine = engine;
        _themeManager = themeManager;
        _localization = localization;
        _exitApplication = exitApplication;
        _logsDirectory = logsDirectory;

        (_trayIcon, _ownsIcon, bool loadedCustom) = LoadTrayIcon();
        IconLoaded = loadedCustom;

        _regularMenuFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Regular);
        _boldMenuFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Bold);

        _contextMenu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Font = _regularMenuFont,
            Renderer = new AtcMenuRenderer(() => _themeManager.IsDark),
        };
        _contextMenu.Opening += OnContextMenuOpening;
        RebuildContextMenu();

        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "All The Control (ATC)",
            Icon = _trayIcon,
            ContextMenuStrip = _contextMenu,
        };
        _notifyIcon.MouseClick += OnNotifyIconMouseClick;
        _notifyIcon.MouseDoubleClick += OnNotifyIconMouseDoubleClick;

        RegisterTrayIcon("init");

        if (!IsRegistered && FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero)
        {
            StartRetryRegistrationTimer();
        }

        _localization.LocaleChanged += OnLocaleChanged;
    }

    private void RegisterTrayIcon(string phase)
    {
        if (_disposed) return;
        IntPtr trayWnd = FindWindowW("Shell_TrayWnd", null);
        try
        {
            _notifyIcon.Visible = true;
            IsRegistered = _notifyIcon.Visible;
            LastError = IsRegistered ? null : "NotifyIcon.Visible remained false.";
        }
        catch (Exception ex)
        {
            IsRegistered = false;
            LastError = ex.Message;
        }

        WriteDiagnosticLog(
            $"Tray[{phase}] IconLoaded={IconLoaded} IsRegistered={IsRegistered} Shell_TrayWnd=0x{trayWnd.ToInt64():X} LastError={LastError ?? "none"}");
    }

    private void StartRetryRegistrationTimer()
    {
        if (System.Windows.Application.Current?.Dispatcher is null) return;
        _retryTimer = new DispatcherTimer(DispatcherPriority.Background, System.Windows.Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _retryTimer.Tick += (_, _) =>
        {
            if (_disposed || IsRegistered || _retryAttempts >= 3)
            {
                _retryTimer?.Stop();
                return;
            }
            _retryAttempts++;
            RegisterTrayIcon($"retry#{_retryAttempts}");
            if (IsRegistered)
            {
                _retryTimer?.Stop();
            }
        };
        _retryTimer.Start();
    }

    private void OnNotifyIconMouseClick(object? sender, WinForms.MouseEventArgs e)
    {
        if (_disposed || e.Button != WinForms.MouseButtons.Left) return;
        RequestShowFromTray();
    }

    private void OnNotifyIconMouseDoubleClick(object? sender, WinForms.MouseEventArgs e)
    {
        if (_disposed || e.Button != WinForms.MouseButtons.Left) return;
        RequestShowFromTray();
    }

    private void RequestShowFromTray()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastActivateUtc).TotalMilliseconds < 350) return;
        _lastActivateUtc = now;
        DispatchOnUi(ShowOrCreateMainWindow);
    }

    private void OnContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_disposed)
        {
            e.Cancel = true;
            return;
        }
        RebuildContextMenu();
    }

    private void OnLocaleChanged(string _)
    {
        DispatchOnUi(() =>
        {
            if (!_disposed && !_contextMenu.Visible)
            {
                RebuildContextMenu();
            }
        });
    }

    private void RebuildContextMenu()
    {
        if (_disposed) return;

        bool isDark = _themeManager.IsDark;
        Drawing.Color bg = isDark ? Drawing.Color.FromArgb(32, 32, 32) : Drawing.Color.FromArgb(249, 249, 249);
        Drawing.Color fg = isDark ? Drawing.Color.FromArgb(243, 243, 243) : Drawing.Color.FromArgb(26, 26, 26);

        _contextMenu.SuspendLayout();
        _contextMenu.Items.Clear();
        _contextMenu.BackColor = bg;
        _contextMenu.ForeColor = fg;

        var openItem = new WinForms.ToolStripMenuItem(_localization["tray.open_console"])
        {
            Font = _boldMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        openItem.Click += (_, _) => DispatchOnUi(ShowOrCreateMainWindow);
        _contextMenu.Items.Add(openItem);

        var refreshItem = new WinForms.ToolStripMenuItem(_localization["tray.refresh_all"])
        {
            Font = _regularMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        refreshItem.Click += (_, _) => _ = _engine.RefreshAllDevicesAsync();
        _contextMenu.Items.Add(refreshItem);

        _contextMenu.Items.Add(new WinForms.ToolStripSeparator());

        var themeMenu = new WinForms.ToolStripMenuItem(_localization["tray.theme"])
        {
            Font = _regularMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        themeMenu.DropDown.BackColor = bg;
        themeMenu.DropDown.ForeColor = fg;
        foreach (var theme in _themeManager.AvailableThemes)
        {
            var tid = theme.Id;
            var item = new WinForms.ToolStripMenuItem(theme.DisplayName)
            {
                Checked = string.Equals(_themeManager.ActiveThemeId, tid, StringComparison.OrdinalIgnoreCase),
                Font = _regularMenuFont,
                BackColor = bg,
                ForeColor = fg,
            };
            item.Click += (_, _) => DispatchOnUi(() => _themeManager.ApplyTheme(tid, _window, persist: true));
            themeMenu.DropDownItems.Add(item);
        }
        _contextMenu.Items.Add(themeMenu);

        var langMenu = new WinForms.ToolStripMenuItem(_localization["tray.language"])
        {
            Font = _regularMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        langMenu.DropDown.BackColor = bg;
        langMenu.DropDown.ForeColor = fg;
        foreach (var loc in _localization.AvailableLocales)
        {
            var code = loc.Code;
            var item = new WinForms.ToolStripMenuItem(loc.DisplayName)
            {
                Checked = string.Equals(_localization.CurrentLocale, code, StringComparison.OrdinalIgnoreCase),
                Font = _regularMenuFont,
                BackColor = bg,
                ForeColor = fg,
            };
            item.Click += (_, _) => DispatchOnUi(() => _localization.SetLocale(code, persist: true));
            langMenu.DropDownItems.Add(item);
        }
        _contextMenu.Items.Add(langMenu);

        _contextMenu.Items.Add(new WinForms.ToolStripSeparator());

        var exitItem = new WinForms.ToolStripMenuItem(_localization["tray.exit"])
        {
            Font = _regularMenuFont,
            BackColor = bg,
            ForeColor = fg,
        };
        exitItem.Click += (_, _) => DispatchOnUi(_exitApplication);
        _contextMenu.Items.Add(exitItem);

        _contextMenu.ResumeLayout();
    }

    public void ShowOrCreateMainWindow()
    {
        if (_disposed) return;

        if (_window is null)
        {
            _viewModel = new MainViewModel(_engine, _themeManager, _localization, _exitApplication);
            _window = new MainWindow(_viewModel, _themeManager);
            _window.Closed += OnMainWindowClosed;
            _themeManager.ApplyTheme(_themeManager.ActiveThemeId, _window, persist: false);
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Show();
        _window.Topmost = true;
        _window.Topmost = false;
        _window.Activate();

        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }
    }

    public void ShowBalloon(string title, string message, bool isWarning = false)
    {
        if (_disposed || !IsRegistered) return;
        DispatchOnUi(() =>
        {
            if (_disposed || !IsRegistered) return;
            try
            {
                _notifyIcon.ShowBalloonTip(
                    3000,
                    string.IsNullOrEmpty(title) ? "All The Control (ATC)" : title,
                    message ?? string.Empty,
                    isWarning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
            }
            catch { }
        });
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        if (_window is not null)
        {
            _window.Closed -= OnMainWindowClosed;
            _window.DataContext = null;
            _window.Content = null;
            _window = null;
        }

        _viewModel?.Dispose();
        _viewModel = null;

        if (!_disposed && !_shownTrayHintOnce)
        {
            _shownTrayHintOnce = true;
            ShowBalloon("All The Control (ATC)", "已最小化到系统托盘后台守护；右键托盘图标可彻底退出。", isWarning: false);
        }

        GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _retryTimer?.Stop();
        _retryTimer = null;
        _localization.LocaleChanged -= OnLocaleChanged;

        if (_window is not null)
        {
            _window.Closed -= OnMainWindowClosed;
            _window.Close();
            _window = null;
        }
        _viewModel?.Dispose();
        _viewModel = null;

        _notifyIcon.MouseClick -= OnNotifyIconMouseClick;
        _notifyIcon.MouseDoubleClick -= OnNotifyIconMouseDoubleClick;
        _contextMenu.Opening -= OnContextMenuOpening;

        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.ContextMenuStrip = null;
            _notifyIcon.Icon = null;
        }
        catch { }

        IsRegistered = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _regularMenuFont.Dispose();
        _boldMenuFont.Dispose();

        if (_ownsIcon)
        {
            _trayIcon.Dispose();
        }
    }

    private static (Drawing.Icon Icon, bool Owns, bool LoadedCustom) LoadTrayIcon()
    {
        foreach (var uriString in new[]
        {
            "pack://application:,,,/ATC.App;component/Assets/atc.ico",
            "pack://application:,,,/Assets/atc.ico",
        })
        {
            try
            {
                var info = System.Windows.Application.GetResourceStream(new Uri(uriString, UriKind.Absolute));
                if (info?.Stream is not null)
                {
                    using var resStream = info.Stream;
                    using var ms = new MemoryStream();
                    resStream.CopyTo(ms);
                    ms.Position = 0;
                    return (new Drawing.Icon(ms), true, true);
                }
            }
            catch { }
        }

        try
        {
            var diskIco = Path.Combine(AppContext.BaseDirectory, "Assets", "atc.ico");
            if (File.Exists(diskIco))
            {
                return (new Drawing.Icon(diskIco), true, true);
            }
        }
        catch { }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                var extracted = Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null)
                {
                    return (extracted, true, true);
                }
            }
        }
        catch { }

        return (Drawing.SystemIcons.Application, false, false);
    }

    private static void DispatchOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            action();
            return;
        }
        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    private void WriteDiagnosticLog(string line)
    {
        if (string.IsNullOrWhiteSpace(_logsDirectory)) return;
        try
        {
            Directory.CreateDirectory(_logsDirectory);
            var logPath = Path.Combine(_logsDirectory, "app.log");
            File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private sealed class AtcMenuColorTable(Func<bool> isDark) : WinForms.ProfessionalColorTable
    {
        private bool Dark => isDark();
        private Drawing.Color Bg => Dark ? Drawing.Color.FromArgb(32, 32, 32) : Drawing.Color.FromArgb(249, 249, 249);
        private Drawing.Color Hover => Dark ? Drawing.Color.FromArgb(46, 46, 46) : Drawing.Color.FromArgb(232, 232, 232);
        private Drawing.Color Border => Dark ? Drawing.Color.FromArgb(56, 56, 56) : Drawing.Color.FromArgb(212, 212, 212);

        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color MenuBorder => Border;
        public override Drawing.Color MenuItemBorder => Border;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
        public override Drawing.Color SeparatorDark => Border;
        public override Drawing.Color SeparatorLight => Bg;
        public override Drawing.Color CheckBackground => Hover;
        public override Drawing.Color CheckSelectedBackground => Hover;
        public override Drawing.Color CheckPressedBackground => Hover;
    }

    private sealed class AtcMenuRenderer(Func<bool> isDark)
        : WinForms.ToolStripProfessionalRenderer(new AtcMenuColorTable(isDark))
    {
        private Drawing.Color ForegroundColor =>
            isDark() ? Drawing.Color.FromArgb(243, 243, 243) : Drawing.Color.FromArgb(26, 26, 26);

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = ForegroundColor;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(WinForms.ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = ForegroundColor;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            var rect = e.ImageRectangle;
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Drawing.Pen(ForegroundColor, 1.8f);
            float cx = rect.Left + rect.Width * 0.5f;
            float cy = rect.Top + rect.Height * 0.52f;
            g.DrawLines(pen, [
                new Drawing.PointF(cx - 4f, cy),
                new Drawing.PointF(cx - 1.2f, cy + 3.2f),
                new Drawing.PointF(cx + 4.5f, cy - 3.2f),
            ]);
        }
    }
}