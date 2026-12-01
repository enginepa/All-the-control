using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ATC.App.Services;
using ATC.App.ViewModels;
using ATC.App.Views;
using ATC.App.Views.Controls;
using ATC.Core;
using ATC.Core.Discovery;
using ATC.Core.Hosting;
using ATC.Core.Paths;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using WpfColor = System.Windows.Media.Color;

namespace ATC.Tests;

internal static class UiCaptureRunner
{
    private static readonly JsonSerializerOptions AuditJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed record AuditReport(
        DateTimeOffset CapturedAtUtc,
        string OutputDirectory,
        double Dpi,
        List<CaptureAuditEntry> Captures);

    private sealed record CaptureAuditEntry(
        string FileName,
        string PageOrWindow,
        string Theme,
        WindowSizeInfo WindowSize,
        ThemeContrastInfo ThemeContrast,
        ViewCountsInfo Counts,
        bool? OuterNavigationScrollDisabled,
        List<ScrollViewerAuditInfo> ScrollViewers,
        List<ZeroSizeElementInfo> ZeroSizeSamples,
        List<string> Warnings);

    private sealed record WindowSizeInfo(double Width, double Height);

    private sealed record ThemeContrastInfo(
        string SurfaceBackground,
        string CardBackground,
        string PrimaryText,
        string SecondaryText,
        double PrimaryContrastRatio,
        double SecondaryContrastRatio,
        bool ContrastOk);

    private sealed record ViewCountsInfo(
        int Devices,
        int SelectedDeviceControls,
        int SelectedDeviceMetrics,
        int KeymapBindings,
        int AutomationRules,
        int SupportedDevices,
        int Instances,
        int VisibleFrameworkElements,
        int ZeroSizeVisibleControls);

    private sealed record ScrollViewerAuditInfo(
        string Name,
        string OwnerType,
        double ViewportHeight,
        double ExtentHeight,
        double ScrollableHeight,
        string VerticalVisibility,
        bool CanScroll);

    private sealed record ZeroSizeElementInfo(
        string TypeName,
        string Name,
        string ParentType,
        double ActualWidth,
        double ActualHeight,
        string Snippet);

    public static int Run(string? outputDirArg, string realPluginsDir, string realLocalesDir)
    {
        var outputDir = string.IsNullOrWhiteSpace(outputDirArg)
            ? Path.Combine(Path.GetTempPath(), "atc_ui_capture_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"))
            : Path.GetFullPath(outputDirArg);
        Directory.CreateDirectory(outputDir);

        var tempDataDir = Path.Combine(Path.GetTempPath(), "atc_ui_capture_data_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDataDir);

        DesktopPreferencesService.AllowRegistryWrites = false;
        Console.WriteLine($"=== UI CAPTURE & AUDIT START (out={outputDir}, tempData={tempDataDir}) ===");

        Exception? threadEx = null;
        var captures = new List<CaptureAuditEntry>();

        var thread = new Thread(() =>
        {
            System.Windows.Application? app = System.Windows.Application.Current;
            try
            {
                if (app is null)
                {
                    app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
                    app.Resources.MergedDictionaries.Add(new ControlsDictionary());
                    app.Resources["BoolToVis"] = new BooleanToVisibilityConverter();
                }

                // Seed sanitized mock EcoFlow account.json in tempDataDir so EcoFlowAccountStore never falls back to repo data/
                var mockEcoAcctDir = Path.Combine(tempDataDir, "plugins", "ecoflow.delta3");
                Directory.CreateDirectory(mockEcoAcctDir);
                File.WriteAllText(
                    Path.Combine(mockEcoAcctDir, "account.json"),
                    """
                    {
                      "region": "cn",
                      "user_id": "1000000000000000001",
                      "auto_bind": false,
                      "sn_owner_map": {},
                      "account_summary": { "account": "demo@example.com", "name": "Demo User" },
                      "devices": [
                        { "sn": "P231DEMO00000001", "device_name": "EcoFlow DELTA 3 Demo", "product_name": "DELTA 3", "is_delta3": true, "online": true }
                      ]
                    }
                    """,
                    Encoding.UTF8);

                var paths = new PortablePaths(
                    baseDirectory: AppContext.BaseDirectory,
                    dataDirectory: tempDataDir,
                    pluginsDirectory: realPluginsDir,
                    localesDirectory: realLocalesDir);

                var engine = new AtcEngine(
                    paths: paths,
                    startDiscoveryLoop: false,
                    hidEnumeratorOverride: () => [],
                    overrideGatewayPort: 17650,
                    dryRunPower: true);

                try
                {
                    engine.Catalog.Scan(realPluginsDir);
                    PluginWindowRegistry.RegisterFromPlugins(engine.Catalog.Plugins.Values);

                    var themeMgr = new ThemeManager(string.Empty, engine.Database);
                    themeMgr.ApplyTheme(ThemeManager.DarkThemeId, persist: false);

                    var loc = new LocalizationService(realLocalesDir, engine.Database);
                    loc.SetLocale("zh_CN", persist: false);

                    using var vm = new MainViewModel(
                        engine,
                        themeMgr,
                        loc,
                        () => { },
                        () => "Registered (v4, GUID:demo-0000, Icon=16x16, Custom=True, Err=none)",
                        () => "Registered (v4, GUID:demo-0000, Icon=16x16, Custom=True, Err=none)");
                    SeedRealisticSnapshots(engine, vm);

                    var win = new MainWindow(vm, themeMgr)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        Width = 1280,
                        Height = 840,
                        ShowActivated = false,
                    };
                    win.Show();
                    WaitAndPump(450);

                    // 1. Devices page (Dark, Light, & English Dark)
                    win.NavigateTo("devices");
                    WaitAndPump(450);
                    captures.Add(CaptureWindow(win, outputDir, "01_devices_dark.png", "MainWindow:devices(zh:dark)", "dark", vm));

                    vm.IsDarkTheme = false;
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "01_devices_light.png", "MainWindow:devices(zh:light)", "light", vm));

                    vm.IsDarkTheme = true;
                    vm.SelectedLocale = "en_US";
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "01_devices_en_dark.png", "MainWindow:devices(en:dark)", "dark", vm));
                    vm.SelectedLocale = "zh_CN";
                    WaitAndPump(300);

                    // 2. Control page - EcoFlow DELTA 3 (Plugin-managed tabs + outer collapsible telemetry drawer)
                    var ecoCard = vm.Devices.First(d => d.PluginId.Equals("ecoflow.delta3", StringComparison.OrdinalIgnoreCase));
                    var inphicCard = vm.Devices.First(d => d.PluginId.Equals("inphic.mouse", StringComparison.OrdinalIgnoreCase));
                    var langtuCard = vm.Devices.First(d => d.PluginId.Equals("langtu.l1", StringComparison.OrdinalIgnoreCase));

                    // 2a. EcoFlow: Power tab (default collapsed drawer -> shows ← handle + only Power & Account tabs)
                    vm.IsDeveloperMode = false;
                    vm.IsTelemetryDrawerExpanded = false;
                    vm.SelectedDevice = ecoCard;
                    win.NavigateTo("control");
                    WaitAndPump(450);
                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.Id == "power");
                    WaitAndPump(300);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_ecoflow_dark.png", "MainWindow:control(ecoflow:power:collapsed)", "dark", vm));

                    // 2b. EcoFlow: Power tab with right telemetry drawer expanded + dirty control highlight
                    vm.IsTelemetryDrawerExpanded = true;
                    var ecoChargeSlider = vm.SelectedDeviceControls.FirstOrDefault(c => c.ControlId == "ac_charge_watts");
                    if (ecoChargeSlider is not null) ecoChargeSlider.NumericValue = 900;
                    WaitAndPump(450);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_ecoflow_drawer_dark.png", "MainWindow:control(ecoflow:power:drawer_expanded)", "dark", vm));
                    ecoChargeSlider?.SyncFromHardware(300, force: true);

                    // 2c. EcoFlow: Account & Auth tab (drawer stays expanded across tabs!)
                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.Id == "account");
                    WaitAndPump(300);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_ecoflow_account_dark.png", "MainWindow:control(ecoflow:account:drawer_expanded)", "dark", vm));

                    // 2d. EcoFlow: Light theme with drawer expanded + dirty badge check
                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.Id == "power");
                    vm.IsDarkTheme = false;
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_ecoflow_drawer_light.png", "MainWindow:control(ecoflow:power:drawer_light)", "light", vm));
                    vm.IsDarkTheme = true;
                    WaitAndPump(300);

                    // 2e. EcoFlow: Developer Mode enabled -> Debug tab with dirty RawConfigJson indicator
                    vm.IsTelemetryDrawerExpanded = false;
                    vm.IsDeveloperMode = true;
                    WaitAndPump(350);
                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.IsDebugKind);
                    vm.RawConfigJson = vm.RawConfigJson + "\n";
                    WaitAndPump(300);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_ecoflow_debug_dark.png", "MainWindow:control(ecoflow:debug)", "dark", vm));
                    vm.ReloadRawConfigCommand.Execute(null);
                    vm.IsDeveloperMode = false;
                    WaitAndPump(250);

                    // 2f. Control page - INPHIC IN9 PRO (Basic + Keymap with drawer + Lighting with RGB Matrix)
                    vm.SelectedDevice = inphicCard;
                    vm.IsTelemetryDrawerExpanded = false;
                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.Id == "basic");
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_inphic_dark.png", "MainWindow:control(inphic:basic:collapsed)", "dark", vm));

                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.Id == "keymap");
                    vm.IsTelemetryDrawerExpanded = true;
                    WaitAndPump(450);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_inphic_keymap_dark.png", "MainWindow:control(inphic:keymap:drawer_expanded)", "dark", vm));

                    vm.IsTelemetryDrawerExpanded = false;
                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.Id == "lighting");
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_inphic_lighting_dark.png", "MainWindow:control(inphic:lighting:collapsed)", "dark", vm));

                    // 2g. Control page - LANGTU-L1 K600T (Lighting & RGB Matrix + Keymap/Macro with drawer)
                    vm.SelectedDevice = langtuCard;
                    vm.IsTelemetryDrawerExpanded = false;
                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.Id == "lighting");
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_langtu_dark.png", "MainWindow:control(langtu:lighting:collapsed)", "dark", vm));

                    vm.SelectedControlTab = vm.SelectedDeviceTabs.FirstOrDefault(t => t.Id == "keymap");
                    vm.IsTelemetryDrawerExpanded = true;
                    WaitAndPump(450);
                    captures.Add(CaptureWindow(win, outputDir, "02_control_langtu_keymap_dark.png", "MainWindow:control(langtu:keymap:drawer_expanded)", "dark", vm));
                    vm.IsTelemetryDrawerExpanded = false;
                    WaitAndPump(300);

                    // 3. Supported Devices Catalog (Brand mode Dark & Light + Plugin mode Dark)
                    vm.CatalogGroupingMode = CatalogGroupingMode.ByBrand;
                    win.NavigateTo("catalog");
                    WaitAndPump(450);
                    captures.Add(CaptureWindow(win, outputDir, "03_catalog_dark.png", "MainWindow:catalog(brand)", "dark", vm));

                    vm.IsDarkTheme = false;
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "03_catalog_light.png", "MainWindow:catalog(brand)", "light", vm));

                    vm.IsDarkTheme = true;
                    vm.CatalogGroupingMode = CatalogGroupingMode.ByPlugin;
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "03_catalog_plugin_dark.png", "MainWindow:catalog(plugin)", "dark", vm));
                    vm.CatalogGroupingMode = CatalogGroupingMode.ByBrand;

                    // 4. Automation page (Chinese Dark with Device Control action, Edit Mode Light, & English Dark)
                    vm.NewRuleDeviceId = ecoCard.LogicalDeviceId;
                    vm.NewRuleMetricKey = "battery_percent";
                    vm.SelectedRulePreconditionId = "not_charging";
                    vm.SelectedRuleActionKind = ActionKind.SetDeviceControl;
                    vm.SelectedActionTargetDeviceId = langtuCard.LogicalDeviceId;
                    win.NavigateTo("automation");
                    WaitAndPump(450);
                    captures.Add(CaptureWindow(win, outputDir, "04_automation_dark.png", "MainWindow:automation(zh:dark)", "dark", vm));

                    if (vm.AutomationRules.Count > 0)
                    {
                        vm.AutomationRules[0].EditCommand.Execute(null);
                    }
                    vm.IsDarkTheme = false;
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "04_automation_edit_light.png", "MainWindow:automation(edit:light)", "light", vm));
                    vm.CancelEditAutomationRuleCommand.Execute(null);
                    vm.IsDarkTheme = true;
                    vm.SelectedLocale = "en_US";
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "04_automation_en_dark.png", "MainWindow:automation(en:dark)", "dark", vm));
                    vm.SelectedLocale = "zh_CN";
                    WaitAndPump(300);

                    // 5. Settings page (Top Dark, Custom Backdrop Dark, Bottom Dev Dark, Gateway Expanded Dark, Light, & English Dark)
                    win.NavigateTo("settings");
                    WaitAndPump(450);
                    captures.Add(CaptureWindow(win, outputDir, "05_settings_dark.png", "MainWindow:settings(zh:dark)", "dark", vm));

                    vm.SelectedBackdropStyle = ThemeManager.BackdropCustomImage;
                    WaitAndPump(300);
                    captures.Add(CaptureWindow(win, outputDir, "05_settings_backdrop_dark.png", "MainWindow:settings(custom_backdrop)", "dark", vm));
                    vm.SelectedBackdropStyle = ThemeManager.BackdropMica;
                    WaitAndPump(250);

                    vm.IsDeveloperMode = true;
                    WaitAndPump(250);
                    ScrollFirstPageScrollViewerToBottom(win);
                    WaitAndPump(250);
                    captures.Add(CaptureWindow(win, outputDir, "05_settings_dev_dark.png", "MainWindow:settings(dev:collapsed_gw)", "dark", vm));

                    ExpandNamedCardExpander(win, "AdvancedGatewayExpander", true);
                    WaitAndPump(250);
                    ScrollFirstPageScrollViewerToBottom(win);
                    WaitAndPump(250);
                    captures.Add(CaptureWindow(win, outputDir, "05_settings_gateway_expanded_dark.png", "MainWindow:settings(gw_expanded)", "dark", vm));
                    ExpandNamedCardExpander(win, "AdvancedGatewayExpander", false);

                    vm.IsDarkTheme = false;
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "05_settings_light.png", "MainWindow:settings(zh:light)", "light", vm));

                    vm.IsDarkTheme = true;
                    vm.SelectedLocale = "en_US";
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(win, outputDir, "05_settings_en_dark.png", "MainWindow:settings(en:dark)", "dark", vm));
                    vm.SelectedLocale = "zh_CN";
                    WaitAndPump(300);

                    // 8. Instances page opened from Settings -> Developer Diagnostics (Dark)
                    vm.OpenInstancesMonitorCommand.Execute(null);
                    WaitAndPump(450);
                    captures.Add(CaptureWindow(win, outputDir, "08_instances_dark.png", "MainWindow:instances", "dark", vm));

                    // 6. Dynamically Loaded Plugin Extension Window (Dark)
                    var ecoCtx = vm.CreatePluginWindowContext("ecoflow.delta3", ecoCard.Model);
                    var ecoWin = PluginWindowRegistry.CreateWindow("ecoflow.delta3", "ecoflow_account", ecoCtx);
                    ecoWin.WindowStartupLocation = WindowStartupLocation.Manual;
                    ecoWin.Left = -20000;
                    ecoWin.Top = -20000;
                    ecoWin.Width = 860;
                    ecoWin.Height = 660;
                    ecoWin.ShowActivated = false;
                    ecoWin.Show();
                    WaitAndPump(350);
                    captures.Add(CaptureWindow(ecoWin, outputDir, "06_ecoflow_account_dark.png", "EcoFlowAccountWindow", "dark", vm));
                    ecoWin.Close();

                    // 7. Power Countdown Window (Dark)
                    var pwdWin = new PowerCountdownWindow(_ => true)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowActivated = false,
                    };
                    pwdWin.UpdateCountdown(new PowerCountdownEvent
                    {
                        RequestId = "sim-power-01",
                        RuleName = "UPS 极低电量自动休眠",
                        Action = PowerActionKind.Hibernate,
                        RemainingSeconds = 48,
                        DryRun = true,
                        Reason = "EcoFlow DELTA 3: battery_percent=10 (Lte 15)",
                    });
                    pwdWin.Show();
                    WaitAndPump(300);
                    captures.Add(CaptureWindow(pwdWin, outputDir, "07_power_countdown_dark.png", "PowerCountdownWindow", "dark", vm));
                    pwdWin.Close();

                    win.Close();
                }
                finally
                {
                    engine.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                app?.Shutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        try
        {
            Directory.Delete(tempDataDir, recursive: true);
        }
        catch { }

        if (threadEx is not null)
        {
            Console.Error.WriteLine($"[UI_CAPTURE_FAIL] {threadEx}");
            return 1;
        }

        var report = new AuditReport(DateTimeOffset.UtcNow, outputDir, 96.0, captures);
        var auditPath = Path.Combine(outputDir, "ui_audit.json");
        File.WriteAllText(auditPath, JsonSerializer.Serialize(report, AuditJsonOptions), Encoding.UTF8);

        Console.WriteLine($"Captured {captures.Count} screenshots + ui_audit.json at: {outputDir}");
        foreach (var c in captures)
        {
            Console.WriteLine(
                $"  [SHOT] {c.FileName} ({c.WindowSize.Width:F0}x{c.WindowSize.Height:F0}) " +
                $"contrast={c.ThemeContrast.PrimaryContrastRatio:F2}:1 ok={c.ThemeContrast.ContrastOk} " +
                $"ctrls={c.Counts.SelectedDeviceControls} metrics={c.Counts.SelectedDeviceMetrics} " +
                $"zeroSize={c.Counts.ZeroSizeVisibleControls} warnings={c.Warnings.Count}");
        }
        Console.WriteLine("UI_CAPTURE_PASSED");
        return 0;
    }

    private static void SeedRealisticSnapshots(AtcEngine engine, MainViewModel vm)
    {
        var now = DateTimeOffset.UtcNow;

        // 1. EcoFlow DELTA 3 (29 real-structure metrics, 13 controls, no RGB matrix)
        var ecoPlugin = engine.Catalog.Plugins["ecoflow.delta3"];
        var ecoCaps = ecoPlugin.GetEffectiveCapabilities("delta3");
        ecoPlugin.Translations.TryGetValue("zh_CN", out var ecoTr);
        var ecoDev = new LogicalDevice
        {
            LogicalDeviceId = "ecoflow.delta3:sn:P231ZC1APH7P0292",
            PluginId = "ecoflow.delta3",
            DeviceProfileId = "delta3",
            DisplayName = "EcoFlow DELTA 3",
            CanonicalUid = "P231ZC1APH7P0292",
            SerialNumber = "P231ZC1APH7P0292",
            IsOnline = true,
            Status = DeviceStatus.Online,
            ActiveTransport = TransportKind.Ble,
            ActiveEndpointKey = "ble:58:8C:81:43:89:8A",
            PreferredTransport = TransportPreference.Auto,
            LastRefreshedUtc = now,
            Capabilities = ecoCaps,
            Controls = PluginCatalog.BuildControlsFromCapabilities(ecoCaps, ecoTr),
            Endpoints =
            [
                new ChannelEndpoint
                {
                    EndpointKey = "ble:58:8C:81:43:89:8A",
                    Transport = TransportKind.Ble,
                    State = EndpointState.Active,
                    BleAddress = "58:8C:81:43:89:8A",
                    SerialNumber = "P231ZC1APH7P0292",
                },
            ],
            Config = new()
            {
                ["ac_output"] = true,
                ["dc_12v_output"] = false,
                ["usb_output"] = false,
                ["xboost_enabled"] = false,
                ["beep_enabled"] = false,
                ["bypass_output_disable"] = false,
                ["ac_charge_watts"] = 300,
                ["max_charge_soc"] = 95,
                ["min_discharge_soc"] = 0,
                ["lcd_brightness"] = 60,
                ["screen_off_time_sec"] = 300,
            },
            LastTelemetry = new TelemetrySnapshot
            {
                BatteryPercent = 93,
                Charging = false,
                TemperatureC = 27,
                Metrics = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["ac_in_chg_pow_max"] = Metric("ac_in_chg_pow_max", 300, "W", now),
                    ["ac_in_w"] = Metric("ac_in_w", 158, "W", now),
                    ["ac_out_open"] = Metric("ac_out_open", true, "", now),
                    ["ac_out_w"] = Metric("ac_out_w", 158, "W", now),
                    ["ac_standby_time"] = Metric("ac_standby_time", 0, "min", now),
                    ["auth_status"] = Metric("auth_status", "authenticated", "", now),
                    ["battery_percent"] = Metric("battery_percent", 93, "%", now),
                    ["bypass_out_disable"] = Metric("bypass_out_disable", false, "", now),
                    ["charging"] = Metric("charging", false, "", now),
                    ["dc_12v_w"] = Metric("dc_12v_w", 0, "W", now),
                    ["dc_out_open"] = Metric("dc_out_open", false, "", now),
                    ["dc_standby_time"] = Metric("dc_standby_time", 120, "min", now),
                    ["dev_standby_time"] = Metric("dev_standby_time", 0, "min", now),
                    ["en_beep"] = Metric("en_beep", false, "", now),
                    ["errcode"] = Metric("errcode", 0, "", now),
                    ["input_power_w"] = Metric("input_power_w", 165, "W", now),
                    ["lcd_light"] = Metric("lcd_light", 60, "%", now),
                    ["max_charge_soc"] = Metric("max_charge_soc", 95, "%", now),
                    ["min_discharge_soc"] = Metric("min_discharge_soc", 0, "%", now),
                    ["model"] = Metric("model", "PD323 (DELTA 3)", "", now),
                    ["output_power_w"] = Metric("output_power_w", 165, "W", now),
                    ["packets_rx"] = Metric("packets_rx", 42, "", now),
                    ["pv_w"] = Metric("pv_w", 0, "W", now),
                    ["remain_time_min"] = Metric("remain_time_min", 12927, "min", now),
                    ["screen_off_time"] = Metric("screen_off_time", 300, "s", now),
                    ["sn"] = Metric("sn", "P231ZC1APH7P0292", "", now),
                    ["usb_switch"] = Metric("usb_switch", false, "", now),
                    ["usb_typec_w"] = Metric("usb_typec_w", 0, "W", now),
                    ["xboost_en"] = Metric("xboost_en", false, "", now),
                },
            },
        };

        // 2. INPHIC IN9 PRO (12 real-structure metrics, 32-bit x86 mouse, keymap capable)
        var inphicPlugin = engine.Catalog.Plugins["inphic.mouse"];
        var inphicCaps = inphicPlugin.GetEffectiveCapabilities("in9_pro");
        inphicPlugin.Translations.TryGetValue("zh_CN", out var inphicTr);
        var inphicDev = new LogicalDevice
        {
            LogicalDeviceId = "inphic.mouse:hw:30f6372541869545",
            PluginId = "inphic.mouse",
            DeviceProfileId = "in9_pro",
            DisplayName = "INPHIC IN9 PRO",
            CanonicalUid = "30f6372541869545",
            IsOnline = true,
            Status = DeviceStatus.Online,
            ActiveTransport = TransportKind.Dongle24G,
            ActiveEndpointKey = "hid:0x1D57:0xFA65:dongle_fa65_v1",
            PreferredTransport = TransportPreference.Auto,
            LastRefreshedUtc = now,
            Capabilities = inphicCaps,
            Controls = PluginCatalog.BuildControlsFromCapabilities(inphicCaps, inphicTr),
            Endpoints =
            [
                new ChannelEndpoint
                {
                    EndpointKey = "hid:0x1D57:0xFA65:dongle_fa65_v1",
                    Transport = TransportKind.Dongle24G,
                    State = EndpointState.Active,
                    Vid = "0x1D57",
                    Pid = "0xFA65",
                },
            ],
            Config = new()
            {
                ["active_dpi_stage"] = 2,
                ["polling_rate_hz"] = 1000,
                ["light_mode"] = "neon",
            },
            LastTelemetry = new TelemetrySnapshot
            {
                BatteryPercent = 79,
                Charging = false,
                Metrics = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["active_dpi"] = Metric("active_dpi", 1600, "DPI", now),
                    ["active_dpi_stage"] = Metric("active_dpi_stage", 2, "stage", now),
                    ["battery_percent"] = Metric("battery_percent", 79, "%", now),
                    ["charging"] = Metric("charging", false, "", now),
                    ["device_model"] = Metric("device_model", "INPHIC IN9 PRO", "", now),
                    ["dongle_protocol"] = Metric("dongle_protocol", "dongle_fa65_v1", "", now),
                    ["dpi"] = Metric("dpi", 1600, "DPI", now),
                    ["light_mode"] = Metric("light_mode", "neon", "", now),
                    ["packets_sent"] = Metric("packets_sent", 3, "pkt", now),
                    ["polling_rate_hz"] = Metric("polling_rate_hz", 1000, "Hz", now),
                    ["transport"] = Metric("transport", "dongle_24g", "", now),
                    ["vid_pid"] = Metric("vid_pid", "0x1D57:0xFA65", "", now),
                },
            },
        };

        // 3. LANGTU-L1 K600T (7 real-structure metrics, RGB Matrix + USB Macro capable)
        var langtuPlugin = engine.Catalog.Plugins["langtu.l1"];
        var langtuCaps = langtuPlugin.GetEffectiveCapabilities("l1_k600t");
        langtuPlugin.Translations.TryGetValue("zh_CN", out var langtuTr);
        var langtuDev = new LogicalDevice
        {
            LogicalDeviceId = "langtu.l1:sn:8545124150353131",
            PluginId = "langtu.l1",
            DeviceProfileId = "l1_k600t",
            DisplayName = "LANGTU-L1 (K600T)",
            CanonicalUid = "8545124150353131",
            SerialNumber = "8545124150353131",
            IsOnline = true,
            Status = DeviceStatus.Online,
            ActiveTransport = TransportKind.Dongle24G,
            ActiveEndpointKey = "hid:0x1A2C:0x7FFF:8545124150353131",
            PreferredTransport = TransportPreference.Auto,
            LastRefreshedUtc = now,
            Capabilities = langtuCaps,
            Controls = PluginCatalog.BuildControlsFromCapabilities(langtuCaps, langtuTr),
            Endpoints =
            [
                new ChannelEndpoint
                {
                    EndpointKey = "hid:0x1A2C:0x7FFF:8545124150353131",
                    Transport = TransportKind.Dongle24G,
                    State = EndpointState.Active,
                    Vid = "0x1A2C",
                    Pid = "0x7FFF",
                    SerialNumber = "8545124150353131",
                },
            ],
            Config = new()
            {
                ["light_mode"] = "ambilight",
                ["brightness"] = 5,
                ["speed"] = 4,
                ["keymap_bindings"] = new List<Dictionary<string, object?>>
                {
                    new() { ["key_id"] = "F1", ["action_type"] = "keycode", ["value"] = "F12" },
                    new()
                    {
                        ["key_id"] = "Q",
                        ["action_type"] = "macro",
                        ["repeat_times"] = 2,
                        ["value"] = new List<Dictionary<string, object>>
                        {
                            new() { ["key"] = "Ctrl", ["delay_ms"] = 15 },
                            new() { ["key"] = "C", ["delay_ms"] = 20 },
                            new() { ["key"] = "Enter", ["delay_ms"] = 25 },
                        },
                    },
                },
            },
            LastTelemetry = new TelemetrySnapshot
            {
                Metrics = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["brightness"] = Metric("brightness", 5, "level(0-5)", now),
                    ["firmware_version"] = Metric("firmware_version", "N/A (2.4G)", "", now),
                    ["light_mode"] = Metric("light_mode", "ambilight", "", now),
                    ["packets_sent"] = Metric("packets_sent", 1, "pkt", now),
                    ["speed"] = Metric("speed", 4, "level(1-5)", now),
                    ["transport"] = Metric("transport", "dongle_24g", "", now),
                    ["vid_pid"] = Metric("vid_pid", "0x1A2C:0x7FFF", "", now),
                },
            },
        };

        vm.Devices.Clear();
        foreach (var dev in new[] { ecoDev, inphicDev, langtuDev })
        {
            var card = new DeviceCardViewModel(
                dev,
                _ => Task.CompletedTask,
                _ => Task.CompletedTask,
                _ => Task.CompletedTask,
                (_, _) => Task.CompletedTask,
                (_, _) => Task.CompletedTask,
                c => vm.SelectedDevice = c,
                vm.L,
                pid => engine.Catalog.Plugins.TryGetValue(pid, out var pl) ? pl : null);
            vm.Devices.Add(card);
        }
        vm.RefreshAutomationDeviceOptions();
        vm.SelectedDevice = vm.Devices[0];

        // Seed realistic custom device groups for DevicesPage tabs & card group badges
        var grpDesk = vm.CreateDeviceGroup("桌面外设");
        var grpPower = vm.CreateDeviceGroup("储能电源");
        if (grpPower is not null) vm.AssignDeviceToGroup(ecoDev.LogicalDeviceId, grpPower.Id);
        if (grpDesk is not null)
        {
            vm.AssignDeviceToGroup(inphicDev.LogicalDeviceId, grpDesk.Id);
            vm.AssignDeviceToGroup(langtuDev.LogicalDeviceId, grpDesk.Id);
        }
        vm.SelectedDeviceGroup = vm.DeviceGroups.FirstOrDefault();
        vm.ApplyDeviceGroupFilter();

        // Seed concrete device-bound Automation rules (DeviceName:MetricKey) & sample execution log
        engine.Automation.SaveRule(new AutomationRule
        {
            Id = "demo_ecoflow_low_battery_warn",
            Name = "EcoFlow 低电量预警 (<= 20% 提醒)",
            Enabled = true,
            Trigger = new AutomationTrigger
            {
                Kind = TriggerKind.TelemetryThreshold,
                DeviceId = ecoDev.LogicalDeviceId,
                DeviceName = ecoDev.DisplayName,
                MetricKey = "battery_percent",
                MetricBinding = AutomationTrigger.FormatMetricBinding(ecoDev.DisplayName, "battery_percent"),
                Operator = ComparisonOp.Lte,
                Threshold = 20,
            },
            Conditions = [new AutomationCondition { Field = "charging", Operator = ComparisonOp.Eq, ExpectedValue = "false" }],
            Actions =
            [
                new AutomationAction
                {
                    Kind = ActionKind.Notify,
                    NotificationTitle = "EcoFlow 电源电量过低警告",
                    NotificationMessage = "EcoFlow DELTA 3 电量低于 20% 且未处于充电状态，请注意保存工作。",
                    PlaySound = true,
                },
            ],
            Hysteresis = 5,
            SustainedSeconds = 10,
            CooldownSeconds = 300,
        });
        engine.Automation.SaveRule(new AutomationRule
        {
            Id = "demo_ecoflow_critical_shutdown",
            Name = "EcoFlow 极低电量自动关机保护 (<= 10% 倒计时 60s)",
            Enabled = true,
            Trigger = new AutomationTrigger
            {
                Kind = TriggerKind.TelemetryThreshold,
                DeviceId = ecoDev.LogicalDeviceId,
                DeviceName = ecoDev.DisplayName,
                MetricKey = "battery_percent",
                MetricBinding = AutomationTrigger.FormatMetricBinding(ecoDev.DisplayName, "battery_percent"),
                Operator = ComparisonOp.Lte,
                Threshold = 10,
            },
            Conditions = [new AutomationCondition { Field = "charging", Operator = ComparisonOp.Eq, ExpectedValue = "false" }],
            Actions =
            [
                new AutomationAction
                {
                    Kind = ActionKind.SystemPower,
                    PowerAction = PowerActionKind.Shutdown,
                    CountdownSeconds = 60,
                },
            ],
            Hysteresis = 5,
            SustainedSeconds = 20,
            CooldownSeconds = 600,
        });
        vm.SyncAutomationRules();
        vm.AutomationLogs.Insert(0, new AutomationExecutionRecord
        {
            RuleId = "demo_ecoflow_low_battery_warn",
            RuleName = "EcoFlow 低电量预警 (<= 20% 提醒)",
            TriggerDeviceId = ecoDev.LogicalDeviceId,
            Summary = "EcoFlow DELTA 3:battery_percent=19 (Lte 20) -> Notify(EcoFlow 电源电量过低警告)",
            ExecutedAtUtc = now.AddMinutes(-12),
        });

        // Seed realistic Host Instances
        vm.Instances.Clear();
        vm.Instances.Add(new HostInstanceSummary
        {
            InstanceId = "ecoflow_delta3-7646cf324b5f",
            PluginId = "ecoflow.delta3",
            Arch = ArchKind.X64,
            RunMode = RunMode.Persistent,
            State = "running",
            DeviceStatus = DeviceStatus.Online,
            Pid = 18420,
            PipeName = "atc_pipe_ecoflow_delta3",
            ShmName = "atc_shm_ecoflow_delta3",
            Devices = [ecoDev.LogicalDeviceId],
        });
        vm.Instances.Add(new HostInstanceSummary
        {
            InstanceId = "inphic_mouse-53ed22c99b8e",
            PluginId = "inphic.mouse",
            Arch = ArchKind.X86,
            RunMode = RunMode.Persistent,
            State = "running",
            DeviceStatus = DeviceStatus.Online,
            Pid = 19244,
            PipeName = "atc_pipe_inphic_mouse",
            ShmName = "atc_shm_inphic_mouse",
            Devices = [inphicDev.LogicalDeviceId],
        });
        vm.Instances.Add(new HostInstanceSummary
        {
            InstanceId = "langtu_l1-fe7d8a64593b",
            PluginId = "langtu.l1",
            Arch = ArchKind.X64,
            RunMode = RunMode.Persistent,
            State = "running",
            DeviceStatus = DeviceStatus.Online,
            Pid = 20118,
            PipeName = "atc_pipe_langtu_l1",
            ShmName = "atc_shm_langtu_l1",
            Devices = [langtuDev.LogicalDeviceId],
        });
        vm.SelectedInstance = vm.Instances[0];

        // Seed one ignored endpoint so Settings ignored list renders non-empty too
        vm.IgnoredEndpoints.Add("hid:0x1A2C:0x7FFF:sample_ignored_demo");
    }

    private static MetricValue Metric(string key, object value, string unit, DateTimeOffset ts) => new()
    {
        Key = key,
        Value = value,
        Unit = unit,
        UpdatedAtUtc = ts,
    };

    private static CaptureAuditEntry CaptureWindow(
        Window win,
        string outputDir,
        string fileName,
        string pageOrWindow,
        string theme,
        MainViewModel vm)
    {
        win.UpdateLayout();
        PumpDispatcher(DispatcherPriority.Render);

        int width = Math.Max(1, (int)Math.Round(win.ActualWidth > 0 ? win.ActualWidth : win.Width));
        int height = Math.Max(1, (int)Math.Round(win.ActualHeight > 0 ? win.ActualHeight : win.Height));

        bool isDark = !string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
        WpfColor surfaceColor = ResolveBrushColor(
            "ApplicationBackgroundBrush",
            isDark ? WpfColor.FromRgb(0x20, 0x20, 0x20) : WpfColor.FromRgb(0xF3, 0xF3, 0xF3),
            isDark ? WpfColor.FromRgb(0x20, 0x20, 0x20) : WpfColor.FromRgb(0xF3, 0xF3, 0xF3));

        // Composite onto authentic Win11 Mica base surface before rendering WPF visual tree
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var bgVisual = new DrawingVisual();
        using (var dc = bgVisual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(surfaceColor), null, new Rect(0, 0, width, height));
        }
        rtb.Render(bgVisual);
        rtb.Render(win);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        var fullPath = Path.Combine(outputDir, fileName);
        using (var fs = File.Create(fullPath))
        {
            encoder.Save(fs);
        }

        // Visual tree diagnostics
        var themeContrast = EvaluateThemeContrast(isDark, surfaceColor);
        var scrollViewers = new List<ScrollViewerAuditInfo>();
        var zeroSizeSamples = new List<ZeroSizeElementInfo>();
        int visibleCount = 0;
        int zeroControlCount = 0;

        TraverseVisualTree(win, (fe, parent) =>
        {
            if (!fe.IsVisible) return;
            visibleCount++;

            if (fe is ScrollViewer sv && !string.Equals(sv.Name, "PART_ContentHost", StringComparison.Ordinal))
            {
                scrollViewers.Add(new ScrollViewerAuditInfo(
                    string.IsNullOrWhiteSpace(sv.Name) ? "(unnamed)" : sv.Name,
                    FindNearestOwnerName(sv),
                    Math.Round(sv.ViewportHeight, 1),
                    Math.Round(sv.ExtentHeight, 1),
                    Math.Round(sv.ScrollableHeight, 1),
                    sv.VerticalScrollBarVisibility.ToString(),
                    sv.ScrollableHeight > 0.5 && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled));
            }

            if (IsMeaningfulContentControl(fe, parent) && (fe.ActualWidth < 1.0 || fe.ActualHeight < 1.0))
            {
                zeroControlCount++;
                if (zeroSizeSamples.Count < 15)
                {
                    zeroSizeSamples.Add(new ZeroSizeElementInfo(
                        fe.GetType().Name,
                        fe.Name ?? string.Empty,
                        parent?.GetType().Name ?? string.Empty,
                        Math.Round(fe.ActualWidth, 1),
                        Math.Round(fe.ActualHeight, 1),
                        ExtractSnippet(fe)));
                }
            }
        });

        bool? outerScrollDisabled = win is MainWindow mw ? mw.IsOuterContentScrollDisabled() : null;
        var warnings = new List<string>();
        if (!themeContrast.ContrastOk)
        {
            warnings.Add($"Low text contrast ratio: primary={themeContrast.PrimaryContrastRatio:F2}:1 ({themeContrast.PrimaryText} on {themeContrast.CardBackground})");
        }
        if (outerScrollDisabled == false)
        {
            warnings.Add("MainWindow outer NavigationView DynamicScrollViewer is NOT disabled.");
        }
        if (zeroControlCount > 0)
        {
            warnings.Add($"Detected {zeroControlCount} visible meaningful controls with 0 width/height.");
        }

        return new CaptureAuditEntry(
            fileName,
            pageOrWindow,
            theme,
            new WindowSizeInfo(width, height),
            themeContrast,
            new ViewCountsInfo(
                vm.Devices.Count,
                vm.SelectedDeviceControls.Count,
                vm.SelectedDeviceMetrics.Count,
                vm.KeymapBindings.Count,
                vm.AutomationRules.Count,
                vm.SupportedDevices.Count,
                vm.Instances.Count,
                visibleCount,
                zeroControlCount),
            outerScrollDisabled,
            scrollViewers,
            zeroSizeSamples,
            warnings);
    }

    private static bool IsMeaningfulContentControl(FrameworkElement fe, DependencyObject? parent) => fe switch
    {
        System.Windows.Controls.Primitives.RepeatButton when parent is System.Windows.Controls.Primitives.Track => false,
        Wpf.Ui.Controls.InfoBar ib => ib.IsOpen,
        System.Windows.Controls.TextBlock tb => !string.IsNullOrWhiteSpace(tb.Text),
        System.Windows.Controls.Primitives.ButtonBase => true,
        System.Windows.Controls.ComboBox => true,
        System.Windows.Controls.Slider => true,
        System.Windows.Controls.TextBox => true,
        System.Windows.Controls.ProgressBar => true,
        Wpf.Ui.Controls.Card => true,
        RgbMatrixControl => true,
        _ => false,
    };

    private static string ExtractSnippet(FrameworkElement fe) => fe switch
    {
        System.Windows.Controls.TextBlock tb => tb.Text.Length > 40 ? tb.Text[..40] : tb.Text,
        ContentControl cc when cc.Content is string s => s.Length > 40 ? s[..40] : s,
        _ => string.Empty,
    };

    private static string FindNearestOwnerName(DependencyObject obj)
    {
        var cur = VisualTreeHelper.GetParent(obj);
        while (cur is not null)
        {
            if (cur is Page or Window or TabItem or NavigationView)
            {
                return cur.GetType().Name;
            }
            cur = VisualTreeHelper.GetParent(cur);
        }
        return "VisualRoot";
    }

    private static void TraverseVisualTree(DependencyObject root, Action<FrameworkElement, DependencyObject?> visit, DependencyObject? parent = null)
    {
        if (root is FrameworkElement fe)
        {
            visit(fe, parent);
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            TraverseVisualTree(child, visit, root);
        }
    }

    private static void ScrollFirstPageScrollViewerToBottom(DependencyObject root)
    {
        ScrollViewer? found = null;
        TraverseVisualTree(root, (fe, _) =>
        {
            if (found is null &&
                fe is ScrollViewer sv &&
                sv.IsVisible &&
                !string.Equals(sv.Name, "PART_ContentHost", StringComparison.Ordinal) &&
                sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
                sv.ScrollableHeight > 0.5)
            {
                found = sv;
            }
        });
        found?.ScrollToBottom();
    }

    private static void ExpandNamedCardExpander(DependencyObject root, string name, bool isExpanded)
    {
        CardExpander? found = null;
        TraverseVisualTree(root, (fe, _) =>
        {
            if (found is null && fe is CardExpander ce && string.Equals(ce.Name, name, StringComparison.Ordinal))
            {
                found = ce;
            }
        });
        if (found is not null)
        {
            found.IsExpanded = isExpanded;
        }
    }

    private static ThemeContrastInfo EvaluateThemeContrast(bool isDark, WpfColor surfaceColor)
    {
        WpfColor fallbackCard = isDark ? WpfColor.FromRgb(0x2B, 0x2B, 0x2B) : WpfColor.FromRgb(0xFB, 0xFB, 0xFB);
        WpfColor fallbackPrimary = isDark ? WpfColor.FromRgb(0xFF, 0xFF, 0xFF) : WpfColor.FromRgb(0x1A, 0x1A, 0x1A);
        WpfColor fallbackSecondary = isDark ? WpfColor.FromRgb(0xC5, 0xC5, 0xC5) : WpfColor.FromRgb(0x5C, 0x5C, 0x5C);

        WpfColor cardColor = ResolveBrushColor("CardBackgroundFillColorDefaultBrush", fallbackCard, surfaceColor);
        WpfColor primaryColor = ResolveBrushColor("TextFillColorPrimaryBrush", fallbackPrimary, cardColor);
        WpfColor secondaryColor = ResolveBrushColor("TextFillColorSecondaryBrush", fallbackSecondary, cardColor);

        double primaryRatio = ContrastRatio(primaryColor, cardColor);
        double secondaryRatio = ContrastRatio(secondaryColor, cardColor);

        return new ThemeContrastInfo(
            ColorToHex(surfaceColor),
            ColorToHex(cardColor),
            ColorToHex(primaryColor),
            ColorToHex(secondaryColor),
            Math.Round(primaryRatio, 2),
            Math.Round(secondaryRatio, 2),
            primaryRatio >= 4.5 && secondaryRatio >= 3.0);
    }

    private static WpfColor ResolveBrushColor(string resourceKey, WpfColor fallback, WpfColor backdrop)
    {
        if (System.Windows.Application.Current?.TryFindResource(resourceKey) is SolidColorBrush scb)
        {
            return AlphaComposite(scb.Color, backdrop);
        }
        return fallback;
    }

    private static WpfColor AlphaComposite(WpfColor fg, WpfColor bg)
    {
        if (fg.A == 255) return fg;
        double a = fg.A / 255.0;
        byte r = (byte)Math.Round(fg.R * a + bg.R * (1.0 - a));
        byte g = (byte)Math.Round(fg.G * a + bg.G * (1.0 - a));
        byte b = (byte)Math.Round(fg.B * a + bg.B * (1.0 - a));
        return WpfColor.FromRgb(r, g, b);
    }

    private static double ContrastRatio(WpfColor c1, WpfColor c2)
    {
        double l1 = RelativeLuminance(c1);
        double l2 = RelativeLuminance(c2);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(WpfColor c)
    {
        static double Lin(byte ch)
        {
            double s = ch / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static string ColorToHex(WpfColor c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static void WaitAndPump(int milliseconds)
    {
        PumpDispatcher(DispatcherPriority.Loaded);
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(milliseconds),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        PumpDispatcher(DispatcherPriority.ContextIdle);
        PumpDispatcher(DispatcherPriority.Render);
    }

    private static void PumpDispatcher(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new DispatcherOperationCallback(_ =>
        {
            frame.Continue = false;
            return null;
        }), null);
        Dispatcher.PushFrame(frame);
    }
}
