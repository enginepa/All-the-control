using System.Windows;
using ATC.App.Services;
using ATC.App.Views;
using ATC.Core;
using ATC.Core.Paths;
using ATC.Core.Security;
using ATC.Sdk.Models;

namespace ATC.App;

public partial class App : System.Windows.Application
{
    private SingleInstanceMutex? _singleInstance;
    private AtcEngine? _engine;
    private ThemeManager? _themeManager;
    private LocalizationService? _localization;
    private TrayService? _tray;
    private PowerCountdownWindow? _countdownWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = new PortablePaths();
        paths.EnsureDirectories();

        _singleInstance = SingleInstanceMutex.TryAcquire(paths.BaseDirectory);
        if (!_singleInstance.Acquired)
        {
            bool signalled = _singleInstance.SignalExistingInstance();
            if (!signalled)
            {
                System.Windows.MessageBox.Show(
                    "All The Control (ATC) 已在运行中，请查看系统托盘图标。",
                    "ATC 单实例保护",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown(0);
            return;
        }

        _engine = new AtcEngine(paths);
        _engine.Catalog.Scan(paths.PluginsDirectory);

        _themeManager = new ThemeManager(paths.ThemesDirectory, _engine.Database);
        _themeManager.ApplyTheme(_themeManager.GetSavedOrDefaultThemeId(), persist: false);

        _localization = new LocalizationService(paths.LocalesDirectory, _engine.Database);

        _tray = new TrayService(_engine, _themeManager, _localization, () => _ = ShutdownAppAsync(), paths.LogsDirectory);
        _singleInstance.StartWakeListener(() => Dispatcher.BeginInvoke(() => _tray?.ShowOrCreateMainWindow()));

        _engine.AutomationNotificationRaised += note =>
        {
            if (note.PlaySound) SoundAlertService.PlayAlert(urgent: true);
            _tray?.ShowBalloon(note.Title, note.Message, isWarning: true);
        };
        _engine.PowerCountdownChanged += OnPowerCountdownChanged;

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            _tray.ShowOrCreateMainWindow();
        }

        try
        {
            await _engine.StartAsync();
        }
        catch (Exception ex)
        {
            _tray?.ShowBalloon("All The Control", $"后台服务启动异常: {ex.Message}", isWarning: true);
        }
    }

    private void OnPowerCountdownChanged(PowerCountdownEvent evt)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (evt.Cancelled || evt.Executed)
            {
                _countdownWindow?.Close();
                _countdownWindow = null;
                return;
            }

            if (_countdownWindow is null)
            {
                _countdownWindow = new PowerCountdownWindow(id => _engine?.CancelPowerCountdown(id) ?? false);
                _themeManager?.ApplyTheme(_themeManager.ActiveThemeId, _countdownWindow, persist: false);
                _countdownWindow.Closed += (_, _) => _countdownWindow = null;
                SoundAlertService.PlayAlert(urgent: true);
                _countdownWindow.Show();
            }
            _countdownWindow.UpdateCountdown(evt);
        });
    }

    private async Task ShutdownAppAsync()
    {
        _tray?.Dispose();
        _tray = null;
        if (_engine is not null)
        {
            await _engine.DisposeAsync();
            _engine = null;
        }
        _singleInstance?.Dispose();
        _singleInstance = null;
        Shutdown(0);
    }
}
