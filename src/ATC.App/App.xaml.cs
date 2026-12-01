using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using ATC.App.Services;
using ATC.App.ViewModels;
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
    private string? _logFilePath;
    private int _showingErrorDialog;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = new PortablePaths();
        paths.EnsureDirectories();
        _logFilePath = Path.Combine(paths.LogsDirectory, "app.log");

        RegisterGlobalExceptionHandlers();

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

        bool startMinimizedSetting = string.Equals(
            _engine.Database.GetSetting("start_minimized_to_tray"),
            "true",
            StringComparison.OrdinalIgnoreCase);
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)) ||
                              (startMinimizedSetting && _tray.IsRegistered);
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
            LogException("Startup", ex);
            _tray?.ShowBalloon("All The Control", $"后台服务启动异常: {ex.Message}", isWarning: true);
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;
        AsyncRelayCommand.GlobalExceptionHandler = ex => HandleUiException("AsyncCommand", ex);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        HandleUiException("DispatcherUnhandledException", e.Exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogException("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private void OnCurrentDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            LogException("AppDomainUnhandledException", ex);
        }
    }

    private void HandleUiException(string source, Exception ex)
    {
        LogException(source, ex);
        var message = $"操作未完成：{ex.Message}";

        if (_tray is { IsRegistered: true })
        {
            _tray.ShowBalloon("All The Control", message, isWarning: true);
            return;
        }

        if (Interlocked.Exchange(ref _showingErrorDialog, 1) != 0)
        {
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    System.Windows.MessageBox.Show(
                        message,
                        "All The Control",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                finally
                {
                    Interlocked.Exchange(ref _showingErrorDialog, 0);
                }
            });
        }
        catch
        {
            Interlocked.Exchange(ref _showingErrorDialog, 0);
        }
    }

    private void LogException(string source, Exception ex)
    {
        if (string.IsNullOrWhiteSpace(_logFilePath)) return;
        try
        {
            var dir = Path.GetDirectoryName(_logFilePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [ERROR] [{source}] {ex}{Environment.NewLine}";
            File.AppendAllText(_logFilePath, line, Encoding.UTF8);
        }
        catch
        {
            // Never throw from error logging.
        }
    }

    private void OnPowerCountdownChanged(PowerCountdownEvent evt)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (evt.Cancelled || evt.Executed)
            {
                _countdownWindow?.CompleteAndClose();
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
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException -= OnCurrentDomainUnhandledException;
        AsyncRelayCommand.GlobalExceptionHandler = null;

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
