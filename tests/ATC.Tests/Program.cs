using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using ATC.App.Services;
using ATC.App.ViewModels;
using ATC.App.Views;
using ATC.Core;
using ATC.Core.Discovery;
using ATC.Core.Paths;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;

namespace ATC.Tests;

internal static class Program
{
    private static readonly string LogPath =
        @"C:\Users\Engin\.gemini\antigravity\brain\7f2e0cda-dbd9-4820-89ad-a01bf074eb68\scratch\atc_tests.log";

    private static void Log(string message)
    {
        Console.WriteLine(message);
        Console.Out.Flush();
        try
        {
            File.AppendAllText(LogPath, message + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"ASSERTION FAILED: {message}");
        }
    }

    public static async Task<int> Main(string[] args)
    {
        bool hwProbe = args.Any(a => a.Equals("--real-hardware-probe", StringComparison.OrdinalIgnoreCase));
        if (hwProbe)
        {
            return await RunRealHardwareProbeAsync();
        }

        int captureIdx = Array.FindIndex(args, a => a.Equals("--capture-ui", StringComparison.OrdinalIgnoreCase));
        if (captureIdx >= 0)
        {
            string? outDir = (captureIdx + 1 < args.Length && !args[captureIdx + 1].StartsWith('-'))
                ? args[captureIdx + 1]
                : null;
            return UiCaptureRunner.Run(outDir, FindRealPluginsDirectory(), FindRealLocalesDirectory());
        }

        try { File.Delete(LogPath); } catch { }
        DesktopPreferencesService.AllowRegistryWrites = false;
        Log("ENTER_MAIN");

        var realPluginsDir = FindRealPluginsDirectory();
        var realLocalesDir = FindRealLocalesDirectory();
        var tempRoot = Path.Combine(Path.GetTempPath(), "atc_dotnet_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        var pluginsDir = Path.Combine(tempRoot, "plugins");
        var dataDir = Path.Combine(tempRoot, "data");
        Directory.CreateDirectory(pluginsDir);
        Directory.CreateDirectory(dataDir);

        try
        {
            await TestDynamicPluginAssemblyLoadingAsync(realPluginsDir);
            Log("[PASS] Test 1: AssemblyLoadContext external x64/x86 plugin loading + 32-bit x86 host self-test.");

            WriteMockPlugins(pluginsDir);

            var paths = new PortablePaths(
                baseDirectory: AppContext.BaseDirectory,
                dataDirectory: dataDir,
                pluginsDirectory: pluginsDir,
                localesDirectory: realLocalesDir);

            TestWinUi3I18nPluginWindowsAndKeymap(realPluginsDir, realLocalesDir, dataDir);
            Log("[PASS] Test 2: WinUI 3 FluentWindow + 6 Pages + zh_CN/en_US i18n + EcoFlowAccountWindow + Keymap/Macro + Raw Config/Debug.");

            await using var engine = new AtcEngine(
                paths: paths,
                startDiscoveryLoop: false,
                hidEnumeratorOverride: () => [],
                overrideGatewayPort: 0,
                dryRunPower: true);

            await engine.StartAsync();
            int wsPort = engine.Gateway.ActualPort;
            Assert(wsPort > 0, "Gateway must bind an ephemeral port.");

            await TestWebSocketAuthAsync(engine, wsPort);
            Log("[PASS] Test 3: WebSocket Token auth (401 / 4401 / Bearer / ResetToken / X-ATC-Token + snapshot).");

            await TestCrossProcessIpcAndRefreshAsync(engine, wsPort);
            Log("[PASS] Test 4: Real x64 & x86 host Named Pipe IPC + cross-arch Seqlock SHM + Active Refresh + WS RPC.");

            await TestHttpRestApiAsync(engine, wsPort);
            Log("[PASS] Test 5: Local HTTP REST API (/health, /api/v1/devices/*, /api/v1/instances/*, /api/v1/plugins/* + shared Token auth).");

            await TestMultiModeLifecycleAndDisconnectDeleteAsync(engine);
            Log("[PASS] Test 6: Dynamic UID merge, PreferredTransport switch, Disconnect/Reconnect & Delete/Ignore.");

            await TestAutomationEngineAsync(engine);
            Log("[PASS] Test 7: Generic AutomationEngine (Hysteresis + Sustained + Cooldown + Cancelable Power Countdown).");

            await TestGatewayValidationRollbackAndCommandGuardsAsync(engine, realLocalesDir);
            Log("[PASS] Test 8: AsyncRelayCommand exception guard + Gateway IP/port validation + port conflict rollback & SQLite integrity.");

            await TestDeviceGroupsManualMergeSplitAndCatalogModesAsync(engine, realPluginsDir, realLocalesDir);
            Log("[PASS] Test 9: Custom Device Groups + Manual Merge/Split SQLite persistence + Brand/Plugin Master-Detail Catalog + Demoted Instances.");

            await TestControlPageRefactorAndTelemetryInteractionFixesAsync(realPluginsDir, realLocalesDir);
            Log("[PASS] Test 10: ControlPage plugin-declared tabs + outer collapsible telemetry drawer (#7) + dirty guard (#12) + slider snap/F0 (#13) + in-place metric updates (#14) + keymap SQLite persistence (#15).");

            await TestAutomationUpgradeSettingsExpansionAndLiveSyncAsync(engine, wsPort, realPluginsDir, realLocalesDir);
            Log("[PASS] Test 11: Automation cascading builder + rule edit/debounce reset (#10) + Gateway master switch + 5 backdrops + desktop settings (#11) + full i18n + ThemeChanged + WS ClientCountChanged (#16).");

            await TestStrictDeviceBindingAndBleHostActiveCheckerAsync(engine, realPluginsDir, realLocalesDir);
            Log("[PASS] Test 12: Strict DeviceName:MetricKey automation isolation & legacy wildcard disable (#4) + BLE IsHostActiveChecker wiring (#5).");

            Log("DOTNET_ALL_TESTS_PASSED");
            return 0;
        }
        catch (Exception ex)
        {
            Log($"[FAIL] {ex}");
            return 1;
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static async Task<int> RunRealHardwareProbeAsync()
    {
        var realPluginsDir = FindRealPluginsDirectory();
        var realLocalesDir = FindRealLocalesDirectory();
        var tempData = Path.Combine(Path.GetTempPath(), "atc_hw_probe_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempData);
        Log($"=== READ-ONLY REAL HARDWARE PROBE START (tempData={tempData}, plugins={realPluginsDir}) ===");

        try
        {
            var rawHids = Win32HidEnumerator.Enumerate();
            Log($"HID Enumeration Total Interfaces: {rawHids.Count}");
            foreach (var h in rawHids.Where(x => x.VendorId is 0x1D57 or 0x1A2C))
            {
                Log($"  Target HID -> VID=0x{h.VendorId:X4} PID=0x{h.ProductId:X4} UP=0x{h.UsagePage:X4} U=0x{h.Usage:X4} In={h.InputReportLength} Out={h.OutputReportLength} Feat={h.FeatureReportLength} SN='{h.SerialNumber}' Prod='{h.ProductString}'");
            }

            var paths = new PortablePaths(
                baseDirectory: AppContext.BaseDirectory,
                dataDirectory: tempData,
                pluginsDirectory: realPluginsDir,
                localesDirectory: realLocalesDir);

            await using var engine = new AtcEngine(
                paths: paths,
                startDiscoveryLoop: true,
                overrideGatewayPort: 0,
                dryRunPower: true);

            await engine.StartAsync();
            Log($"PluginCatalog loaded {engine.Catalog.Plugins.Count} plugins ({engine.Catalog.Plugins.Values.Sum(p => p.DeviceProfiles.Count)} device profiles).");

            for (int i = 0; i < 7; i++)
            {
                await Task.Delay(1000);
                await engine.Broker.ScanOnceAsync();
            }

            var devs = engine.Broker.GetAllDevices();
            Log($"Discovered Logical Devices Count: {devs.Count}");
            if (devs.Count > 0)
            {
                var refreshResults = await engine.RefreshAllDevicesAsync();
                foreach (var rr in refreshResults)
                {
                    Log($"  Read-Only Refresh [{rr.LogicalDeviceId}] Success={rr.Success} ({rr.DurationMs} ms) Error='{rr.Error}'");
                }
            }

            devs = engine.Broker.GetAllDevices();
            foreach (var d in devs)
            {
                Log($"  Device: Id={d.LogicalDeviceId} Name='{d.DisplayName}' Plugin={d.PluginId} Profile={d.DeviceProfileId} Status={d.Status} Online={d.IsOnline} Transport={d.ActiveTransport} SN='{d.SerialNumber}'");
                foreach (var ep in d.Endpoints)
                {
                    Log($"    Endpoint: Key={ep.EndpointKey} Transport={ep.Transport} State={ep.State}");
                }
                if (d.LastTelemetry is { } tel)
                {
                    Log($"    Telemetry: Batt={tel.BatteryPercent}% Charging={tel.Charging} Temp={tel.TemperatureC} MetricsCount={tel.Metrics.Count}");
                    foreach (var m in tel.Metrics.OrderBy(k => k.Key))
                    {
                        Log($"      {m.Key} = {m.Value.AsString()} {m.Value.Unit}".TrimEnd());
                    }
                }
            }

            var insts = engine.Scheduler.ListInstances();
            Log($"Active Host Instances Count: {insts.Count}");
            foreach (var inst in insts)
            {
                Log($"  Instance: {inst.InstanceId} Plugin={inst.PluginId} Arch={inst.Arch} State={inst.State} PID={inst.Pid} LastError='{inst.LastError}'");
            }

            Log("=== READ-ONLY REAL HARDWARE PROBE COMPLETE ===");
            return 0;
        }
        catch (Exception ex)
        {
            Log($"[PROBE FAIL] {ex}");
            return 1;
        }
        finally
        {
            try { Directory.Delete(tempData, recursive: true); } catch { }
        }
    }

    private static async Task TestDynamicPluginAssemblyLoadingAsync(string realPluginsDir)
    {
        // 1. Dynamically load external x64 plugin adapters via PluginAssemblyLoadContext
        foreach (var pluginId in new[] { "ecoflow.delta3", "langtu.l1" })
        {
            var pDir = Path.Combine(realPluginsDir, pluginId);
            Assert(
                PluginAssemblyLoader.TryCreateExternalAdapter(pDir, pluginId, out var adapter) && adapter is not null,
                $"PluginAssemblyLoader must dynamically load external x64 plugin '{pluginId}' from '{pDir}'.");
            var loadCtx = AssemblyLoadContext.GetLoadContext(adapter!.GetType().Assembly);
            Assert(loadCtx is PluginAssemblyLoadContext, $"Plugin '{pluginId}' must execute inside PluginAssemblyLoadContext.");
            await adapter.DisposeAsync();
        }

        // 2. Real 32-bit x86 host self-test (PtrSize=4, external ALC plugin loading, declared x86 native DLLs)
        var (x86Exe, x86Dll) = FindX86HostRunner();
        var psi = new ProcessStartInfo
        {
            FileName = x86Exe,
            Arguments = $"exec \"{x86Dll}\" --self-test \"{Path.Combine(realPluginsDir, "inphic.mouse")}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch 32-bit x86 self-test.");
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        Assert(proc.ExitCode == 0 && stdout.Contains("X86_SELFTEST_OK"),
            $"32-bit x86 host self-test failed (exit={proc.ExitCode}): {stdout} {stderr}");
    }

    private static void TestWinUi3I18nPluginWindowsAndKeymap(string realPluginsDir, string realLocalesDir, string tempDataDir)
    {
        Exception? threadEx = null;
        var t = new Thread(() =>
        {
            System.Windows.Application? app = System.Windows.Application.Current;
            try
            {
                if (app is null)
                {
                    app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
                    app.Resources.MergedDictionaries.Add(new ControlsDictionary());
                    app.Resources["BoolToVis"] = new System.Windows.Controls.BooleanToVisibilityConverter();
                }

                var realPaths = new PortablePaths(AppContext.BaseDirectory, tempDataDir, realPluginsDir, realLocalesDir);
                var eng = new AtcEngine(realPaths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);
                try
                {
                    eng.Catalog.Scan(realPluginsDir);
                    PluginWindowRegistry.RegisterFromPlugins(eng.Catalog.Plugins.Values);
                    Assert(eng.Catalog.Plugins["ecoflow.delta3"].UiWindows.Count == 1, "EcoFlow manifest must declare 1 ui_window.");
                    Assert(PluginWindowRegistry.CanOpen("ecoflow.delta3", "ecoflow_account"), "PluginWindowRegistry must dynamically discover external UI plugin window.");

                    var themeMgr = new ThemeManager("", eng.Database);
                    themeMgr.ApplyTheme(ThemeManager.DarkThemeId, persist: false);
                    var loc = new LocalizationService(realLocalesDir, eng.Database);

                    using var vm = new MainViewModel(eng, themeMgr, loc);
                    Assert(eng.Catalog.Plugins.Count >= 3, $"Expected >=3 plugins in catalog, found {eng.Catalog.Plugins.Count}");
                    Assert(vm.SupportedDevices.Count >= 13, $"Expected >=13 supported models, found {vm.SupportedDevices.Count}");
                    Assert(vm.L["nav.devices"] == "设备总览", "Default locale zh_CN nav.devices mismatch.");

                    // Native Shell_NotifyIconW v4 + NIF_GUID + embedded DIB/PNG Assets/atc.ico verification
                    var tmpTrayLog = Path.Combine(tempDataDir, "logs");
                    using (var tray = new TrayService(eng, themeMgr, loc, () => { }, tmpTrayLog))
                    {
                        tray.ShowBalloon("ATC Test", "Tray test balloon");
                        var diag = tray.RebuildAndTestTray();
                        Log($"TrayService registration: {diag}");
                        Assert(tray.IconLoaded, "TrayService failed to load embedded Assets/atc.ico icon.");
                        Assert(tray.IconSource == "embedded", $"TrayService expected embedded DIB/PNG icon source, got '{tray.IconSource}'.");
                        Assert(tray.TrayGuid != Guid.Empty, "TrayService deterministic NIF_GUID must not be empty.");
                        Assert(!string.IsNullOrWhiteSpace(diag), "TrayService diagnostic summary must not be empty.");
                    }

                    // Single-instance secondary launch wake event verification (cross-thread since Win32 Mutex is re-entrant per thread)
                    var wakeKey = "atc_wake_test_" + Guid.NewGuid().ToString("N");
                    using (var primaryLock = ATC.Core.Security.SingleInstanceMutex.TryAcquire(wakeKey))
                    {
                        Assert(primaryLock.Acquired, "Primary SingleInstanceMutex must acquire.");
                        using var wokeSignal = new ManualResetEventSlim(false);
                        primaryLock.StartWakeListener(() => wokeSignal.Set());

                        var secondaryOk = Task.Run(() =>
                        {
                            using var secondaryLock = ATC.Core.Security.SingleInstanceMutex.TryAcquire(wakeKey);
                            return !secondaryLock.Acquired && secondaryLock.SignalExistingInstance();
                        }).GetAwaiter().GetResult();

                        Assert(secondaryOk, "Secondary SingleInstanceMutex must fail to acquire and signal primary.");
                        Assert(wokeSignal.Wait(TimeSpan.FromSeconds(2)), "Primary wake listener must fire when secondary instance launches.");
                    }

                    // Test keymap/macro payload builder for LANGTU & INPHIC
                    var macroSteps = KeymapBindingViewModel.ParseMacroSteps("Q:15, W:30, Enter");
                    Assert(macroSteps.Count == 3 && (int)macroSteps[1]["delay_ms"]! == 30, "Macro parser failed.");
                    var (ltKeys, ltActs, _) = KeymapBindingViewModel.GetPresetsForPlugin("langtu.l1");
                    var row = new KeymapBindingViewModel("Q", "macro", "", ltKeys, ltActs, _ => { }, 3, "Q:15, Enter:25");
                    var kmPayload = KeymapBindingViewModel.BuildKeymapCommandPayload([row]);
                    Assert(kmPayload.ContainsKey("bindings"), "Keymap command payload invalid.");

                    var win = new MainWindow(vm, themeMgr)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowActivated = false,
                    };
                    win.Show();
                    PumpDispatcher(DispatcherPriority.ContextIdle);

                    Assert(!win.HasPrimaryNavItem("instances"), "Instances must be demoted from primary left navigation bar.");
                    Assert(win.HasPrimaryNavItem("devices") && win.HasPrimaryNavItem("control") && win.HasPrimaryNavItem("catalog") && win.HasPrimaryNavItem("automation"),
                        "Primary navigation must keep devices/control/catalog/automation.");

                    foreach (var tag in new[] { "devices", "control", "catalog", "instances", "automation", "settings" })
                    {
                        Assert(win.NavigateTo(tag), $"NavigationView failed to navigate to '{tag}'.");
                        PumpDispatcher(DispatcherPriority.ContextIdle);
                    }

                    // Live locale switch zh_CN -> en_US -> zh_CN
                    vm.SelectedLocale = "en_US";
                    PumpDispatcher(DispatcherPriority.ContextIdle);
                    Assert(vm.L["nav.devices"] == "Devices", "Locale switch to en_US failed.");
                    vm.SelectedLocale = "zh_CN";
                    PumpDispatcher(DispatcherPriority.ContextIdle);

                    // Instantiate dynamically loaded external UI plugin window cleanly
                    var ecoCtx = vm.CreatePluginWindowContext("ecoflow.delta3");
                    var ecoWin = PluginWindowRegistry.CreateWindow("ecoflow.delta3", "ecoflow_account", ecoCtx);
                    ecoWin.WindowStartupLocation = WindowStartupLocation.Manual;
                    ecoWin.Left = -20000;
                    ecoWin.Top = -20000;
                    ecoWin.ShowActivated = false;
                    ecoWin.Show();
                    PumpDispatcher(DispatcherPriority.Background);
                    ecoWin.Close();

                    vm.IsDarkTheme = false;
                    PumpDispatcher(DispatcherPriority.Background);
                    var lightBrush = app.TryFindResource("TextFillColorPrimaryBrush") as System.Windows.Media.SolidColorBrush;
                    Assert(lightBrush is not null && lightBrush.Color.R < 60,
                        $"Light theme TextFillColorPrimaryBrush must be dark text, got {lightBrush?.Color}");

                    vm.IsDarkTheme = true;
                    PumpDispatcher(DispatcherPriority.Background);
                    var darkBrush = app.TryFindResource("TextFillColorPrimaryBrush") as System.Windows.Media.SolidColorBrush;
                    Assert(darkBrush is not null && darkBrush.Color.R > 200,
                        $"Dark theme TextFillColorPrimaryBrush must be light text, got {darkBrush?.Color}");
                    Assert(win.Resources.MergedDictionaries.Count == 0,
                        "MainWindow.Resources must not accumulate overriding per-window ThemesDictionary.");

                    // Test MetricRowViewModel.ValueWithUnit + EcoFlow telemetry-to-control sync & SupportsRgbMatrix=false
                    var metricSample = new MetricRowViewModel { Key = "battery_percent", DisplayName = "SOC", Value = "94", Unit = "%" };
                    Assert(metricSample.ValueWithUnit == "94 %", $"ValueWithUnit mismatch: '{metricSample.ValueWithUnit}'");

                    var ecoPlugin = eng.Catalog.Plugins["ecoflow.delta3"];
                    var ecoDev = new LogicalDevice
                    {
                        LogicalDeviceId = "ecoflow.delta3:sn:TEST01",
                        PluginId = "ecoflow.delta3",
                        DeviceProfileId = "delta3",
                        DisplayName = "EcoFlow DELTA 3 Test",
                        IsOnline = true,
                        Status = DeviceStatus.Online,
                        Capabilities = ecoPlugin.GetEffectiveCapabilities("delta3"),
                        Controls = PluginCatalog.BuildControlsFromCapabilities(ecoPlugin.GetEffectiveCapabilities("delta3")),
                        Config = new() { ["ac_output"] = false, ["beep_enabled"] = true, ["ac_charge_watts"] = 800 },
                        LastTelemetry = new TelemetrySnapshot
                        {
                            BatteryPercent = 94,
                            Metrics = new(StringComparer.OrdinalIgnoreCase)
                            {
                                ["ac_out_open"] = new() { Key = "ac_out_open", Value = true },
                                ["en_beep"] = new() { Key = "en_beep", Value = false },
                                ["ac_in_chg_pow_max"] = new() { Key = "ac_in_chg_pow_max", Value = 300, Unit = "W" },
                                ["max_charge_soc"] = new() { Key = "max_charge_soc", Value = 95, Unit = "%" },
                                ["screen_off_time"] = new() { Key = "screen_off_time", Value = 300, Unit = "s" },
                            },
                        },
                    };
                    var ecoCard = new DeviceCardViewModel(
                        ecoDev,
                        _ => Task.CompletedTask, _ => Task.CompletedTask, _ => Task.CompletedTask,
                        (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, _ => { });
                    Assert(!ecoCard.SupportsRgbMatrix, "EcoFlow DELTA 3 must have SupportsRgbMatrix=false.");
                    vm.Devices.Add(ecoCard);
                    vm.SelectedDevice = ecoCard;
                    Assert(win.NavigateTo("control"), "Navigate to control failed.");
                    PumpDispatcher(DispatcherPriority.ContextIdle);
                    Assert(win.IsOuterContentScrollDisabled(), "NavigationView outer DynamicScrollViewer must be disabled so ControlPage scrolls.");

                    Assert(vm.SelectedDeviceControls.First(c => c.ControlId == "ac_output").BoolValue == true, "ac_output must sync from live ac_out_open.");
                    Assert(vm.SelectedDeviceControls.First(c => c.ControlId == "beep_enabled").BoolValue == false, "beep_enabled must sync from live en_beep.");
                    Assert(Math.Abs(vm.SelectedDeviceControls.First(c => c.ControlId == "ac_charge_watts").NumericValue - 300) < 0.01, "ac_charge_watts must sync from live ac_in_chg_pow_max.");
                    Assert(vm.SelectedDeviceMetrics.First(m => m.Key == "ac_in_chg_pow_max").ValueWithUnit == "300 W", "Control metric ValueWithUnit must display '300 W'.");

                    // Issue #2 regression test: cold-start historical DB device hydration + OnDeviceUpdated control rebuild
                    var histDataDir = Path.Combine(Path.GetTempPath(), "atc_hist_ctrl_" + Guid.NewGuid().ToString("N")[..8]);
                    try
                    {
                        var histPaths = new PortablePaths(AppContext.BaseDirectory, histDataDir, realPluginsDir, realLocalesDir);
                        histPaths.EnsureDirectories();
                        using (var seedDb = new ATC.Core.Storage.AtcDatabase(histPaths.DatabasePath))
                        {
                            seedDb.UpsertLogicalDevice(new LogicalDevice
                            {
                                LogicalDeviceId = "ecoflow.delta3:sn:HIST01",
                                PluginId = "ecoflow.delta3",
                                DeviceProfileId = "delta3",
                                DisplayName = "EcoFlow DELTA 3 Historical",
                                IsOnline = false,
                                Status = DeviceStatus.Offline,
                            });
                        }

                        var histEng = new AtcEngine(histPaths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);
                        try
                        {
                            var histDev = histEng.Broker.GetDevice("ecoflow.delta3:sn:HIST01");
                            Assert(histDev is not null && histDev.Capabilities.Count > 0 && histDev.Controls.Count >= 10,
                                $"Historical device must hydrate Capabilities/Controls on cold AtcEngine ctor (got caps={histDev?.Capabilities.Count}, ctrls={histDev?.Controls.Count}).");

                            using var histVm = new MainViewModel(histEng, themeMgr, loc);
                            Assert(histVm.SelectedDevice is not null && histVm.SelectedDeviceControls.Count >= 10,
                                $"First entry to ControlPage must render historical controls immediately (got {histVm.SelectedDeviceControls.Count}).");

                            // Simulate selected device initially missing Controls/Capabilities, then receiving DeviceUpdated
                            histDev!.Controls = [];
                            histDev.Capabilities = [];
                            var prevSel = histVm.SelectedDevice;
                            histVm.SelectedDevice = null;
                            histVm.SelectedDevice = prevSel;
                            Assert(histVm.SelectedDeviceControls.Count == 0, "Sanity check: empty controls before update.");

                            histEng.Broker.HydrateCatalogMetadata();
                            PumpDispatcher(DispatcherPriority.ContextIdle);
                            Assert(histVm.SelectedDeviceControls.Count >= 10,
                                $"OnDeviceUpdated must rebuild empty SelectedDeviceControls automatically (got {histVm.SelectedDeviceControls.Count}).");
                        }
                        finally
                        {
                            histEng.DisposeAsync().AsTask().GetAwaiter().GetResult();
                        }
                    }
                    finally
                    {
                        try { Directory.Delete(histDataDir, recursive: true); } catch { }
                    }

                    var cancelledByCloseIds = new List<string>();
                    var pwd = new PowerCountdownWindow(id =>
                    {
                        cancelledByCloseIds.Add(id);
                        return true;
                    })
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowActivated = false,
                    };
                    pwd.UpdateCountdown(new PowerCountdownEvent
                    {
                        RequestId = "t1",
                        RuleName = "Test",
                        Action = PowerActionKind.Hibernate,
                        RemainingSeconds = 45,
                        DryRun = true,
                        Reason = "EcoFlow DELTA 3:battery_percent <= 15%",
                    });
                    pwd.Show();
                    PumpDispatcher(DispatcherPriority.Background);
                    pwd.Close();
                    Assert(cancelledByCloseIds.Count == 1 && cancelledByCloseIds[0] == "t1" && pwd.WasCancelledByClose,
                        $"Closing PowerCountdownWindow while active must safely cancel countdown once (count={cancelledByCloseIds.Count}, flag={pwd.WasCancelledByClose}).");

                    int spuriousCancelCount = 0;
                    var pwdDone = new PowerCountdownWindow(_ =>
                    {
                        spuriousCancelCount++;
                        return true;
                    })
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowActivated = false,
                    };
                    pwdDone.UpdateCountdown(new PowerCountdownEvent
                    {
                        RequestId = "t2",
                        RuleName = "TestDone",
                        Action = PowerActionKind.Shutdown,
                        RemainingSeconds = 5,
                        DryRun = true,
                        Reason = "done",
                    });
                    pwdDone.Show();
                    PumpDispatcher(DispatcherPriority.Background);
                    pwdDone.CompleteAndClose();
                    Assert(spuriousCancelCount == 0 && !pwdDone.WasCancelledByClose,
                        "CompleteAndClose must not spuriously invoke user cancel callback.");
                    win.Close();
                }
                finally
                {
                    eng.DisposeAsync().AsTask().GetAwaiter().GetResult();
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
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (threadEx is not null)
        {
            throw new AggregateException("STA WinUI 3 validation failed", threadEx);
        }
    }

    private static async Task TestHttpRestApiAsync(AtcEngine engine, int port)
    {
        using var handler = new HttpClientHandler { UseProxy = false };
        using var http = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        // 1. /health without token -> 200
        var healthResp = await http.GetAsync("/health");
        Assert(healthResp.StatusCode == HttpStatusCode.OK, $"/health expected 200, got {healthResp.StatusCode}");
        var healthJson = await healthResp.Content.ReadAsStringAsync();
        Assert(healthJson.Contains("\"status\":\"ok\""), $"Unexpected /health body: {healthJson}");

        // 2. /api/v1/devices without token -> 401
        var unauthResp = await http.GetAsync("/api/v1/devices");
        Assert(unauthResp.StatusCode == HttpStatusCode.Unauthorized, $"Unauth REST expected 401, got {unauthResp.StatusCode}");

        // 3. Authenticated Bearer GET /api/v1/devices & /api/v1/plugins & /api/v1/instances
        using var reqDevs = new HttpRequestMessage(HttpMethod.Get, "/api/v1/devices");
        reqDevs.Headers.TryAddWithoutValidation("Authorization", $"Bearer {engine.GatewayOptions.Token}");
        var devsResp = await http.SendAsync(reqDevs);
        Assert(devsResp.StatusCode == HttpStatusCode.OK, "Authorized /api/v1/devices expected 200.");
        var devsJson = await devsResp.Content.ReadAsStringAsync();
        Assert(devsJson.Contains("sim.x86_mouse:sn:M-SN-1"), $"Expected device in REST list: {devsJson}");

        using var reqPlugins = new HttpRequestMessage(HttpMethod.Get, "/api/v1/plugins");
        reqPlugins.Headers.TryAddWithoutValidation("X-ATC-Token", engine.GatewayOptions.Token);
        var plugResp = await http.SendAsync(reqPlugins);
        Assert(plugResp.StatusCode == HttpStatusCode.OK, "X-ATC-Token /api/v1/plugins expected 200.");

        // 4. POST /api/v1/devices/{id}/refresh & PUT /api/v1/devices/{id}/config
        var encodedId = WebUtility.UrlEncode("sim.x86_mouse:sn:M-SN-1");
        using var reqRefresh = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/devices/{encodedId}/refresh");
        reqRefresh.Headers.TryAddWithoutValidation("Authorization", $"Bearer {engine.GatewayOptions.Token}");
        var refResp = await http.SendAsync(reqRefresh);
        Assert(refResp.StatusCode == HttpStatusCode.OK, $"REST device refresh expected 200, got {refResp.StatusCode}");
        var refJson = await refResp.Content.ReadAsStringAsync();
        Assert(refJson.Contains("\"success\":true"), $"REST device refresh failed: {refJson}");

        using var reqCfg = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/devices/{encodedId}/config");
        reqCfg.Headers.TryAddWithoutValidation("Authorization", $"Bearer {engine.GatewayOptions.Token}");
        reqCfg.Content = new StringContent("{\"rest_test_key\":42}", Encoding.UTF8, "application/json");
        var cfgResp = await http.SendAsync(reqCfg);
        Assert(cfgResp.StatusCode == HttpStatusCode.OK, "PUT /config expected 200.");
        Assert(engine.Broker.GetDevice("sim.x86_mouse:sn:M-SN-1")?.Config.ContainsKey("rest_test_key") == true,
            "REST PUT /config must update Broker SQLite config.");
    }

    private static int AllocateFreeLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int p = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return p;
    }

    private static async Task TestGatewayValidationRollbackAndCommandGuardsAsync(AtcEngine engine, string realLocalesDir)
    {
        // 1. AsyncRelayCommand local & global exception guards (must not throw/crash and must reset IsRunning)
        Exception? localCaught = null;
        var failingLocalCmd = new AsyncRelayCommand(
            async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("local_boom");
            },
            onException: ex => localCaught = ex);
        await failingLocalCmd.ExecuteAsync();
        Assert(localCaught is InvalidOperationException && localCaught.Message == "local_boom",
            "AsyncRelayCommand must catch exceptions and invoke onException.");
        Assert(!failingLocalCmd.IsRunning && failingLocalCmd.CanExecute(null),
            "AsyncRelayCommand must reset IsRunning and CanExecute after exception.");

        Exception? globalCaught = null;
        var prevGlobal = AsyncRelayCommand.GlobalExceptionHandler;
        try
        {
            AsyncRelayCommand.GlobalExceptionHandler = ex => globalCaught = ex;
            var failingGlobalCmd = new AsyncRelayCommand(() => Task.FromException(new FormatException("global_boom")));
            await failingGlobalCmd.ExecuteAsync();
            Assert(globalCaught is FormatException && globalCaught.Message == "global_boom",
                "AsyncRelayCommand must route unhandled exceptions to GlobalExceptionHandler.");
        }
        finally
        {
            AsyncRelayCommand.GlobalExceptionHandler = prevGlobal;
        }

        // 2. Establish a clean persisted baseline portA on 127.0.0.1
        int portA = AllocateFreeLoopbackPort();
        await engine.UpdateGatewaySettingsAsync("127.0.0.1", portA, false);
        Assert(engine.Gateway.ActualPort == portA, $"Expected gateway bound to portA={portA}, got {engine.Gateway.ActualPort}.");
        Assert(engine.Database.GetSetting("ws_bind_address") == "127.0.0.1" &&
               engine.Database.GetSetting("ws_port") == portA.ToString() &&
               engine.Database.GetSetting("ws_allow_loopback_no_auth") == "False",
            "Baseline valid gateway settings must be persisted to SQLite.");

        using var httpHandler = new HttpClientHandler { UseProxy = false };
        using var http = new HttpClient(httpHandler);

        async Task AssertHealthAliveOnPortAsync(int expectedPort)
        {
            var r = await http.GetAsync($"http://127.0.0.1:{expectedPort}/health");
            Assert(r.StatusCode == HttpStatusCode.OK, $"Gateway /health on 127.0.0.1:{expectedPort} expected 200, got {r.StatusCode}");
        }

        await AssertHealthAliveOnPortAsync(portA);

        // 3. Invalid IP / hostname / port inputs must throw ArgumentException without dirtying SQLite or interrupting listener
        foreach (var (badAddr, badPort) in new[]
        {
            ("localhost", portA),
            ("not_an_ip", portA),
            ("12345", portA),
            ("", portA),
            ("127.0.0.1", 0),
            ("127.0.0.1", -1),
            ("127.0.0.1", 70000),
        })
        {
            bool threwArg = false;
            try
            {
                await engine.UpdateGatewaySettingsAsync(badAddr, badPort, true);
            }
            catch (ArgumentException)
            {
                threwArg = true;
            }
            Assert(threwArg, $"UpdateGatewaySettingsAsync('{badAddr}', {badPort}) must throw ArgumentException.");
            Assert(engine.Database.GetSetting("ws_bind_address") == "127.0.0.1" &&
                   engine.Database.GetSetting("ws_port") == portA.ToString() &&
                   engine.Database.GetSetting("ws_allow_loopback_no_auth") == "False",
                $"Invalid input ('{badAddr}', {badPort}) must not write dirty config to SQLite.");
            Assert(engine.Gateway.ActualPort == portA, "Active gateway port must remain unchanged after invalid input.");
        }
        await AssertHealthAliveOnPortAsync(portA);

        // 4. Occupied port conflict must fail cleanly, automatically roll back to portA, and keep SQLite clean
        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        int occupiedPort = ((IPEndPoint)blocker.LocalEndpoint).Port;

        bool threwConflict = false;
        try
        {
            await engine.UpdateGatewaySettingsAsync("127.0.0.1", occupiedPort, true);
        }
        catch (InvalidOperationException ex)
        {
            threwConflict = ex.Message.Contains(occupiedPort.ToString(), StringComparison.Ordinal);
        }
        Assert(threwConflict, $"Port conflict on {occupiedPort} must throw descriptive InvalidOperationException.");
        Assert(engine.Gateway.ActualPort == portA && engine.GatewayOptions.BindAddress == "127.0.0.1",
            $"Gateway must automatically roll back to 127.0.0.1:{portA} after port conflict (actual={engine.Gateway.ActualPort}).");
        Assert(engine.Database.GetSetting("ws_bind_address") == "127.0.0.1" &&
               engine.Database.GetSetting("ws_port") == portA.ToString() &&
               engine.Database.GetSetting("ws_allow_loopback_no_auth") == "False",
            "Port conflict must not persist dirty config into SQLite.");
        await AssertHealthAliveOnPortAsync(portA);

        // 5. MainViewModel.ApplyGatewaySettingsCommand friendly validation, conflict handling, and valid switch
        var themeMgr = new ThemeManager("", engine.Database);
        var loc = new LocalizationService(realLocalesDir, engine.Database);
        using var vm = new MainViewModel(engine, themeMgr, loc);

        // 5a. Hostname 'localhost' -> friendly error, no crash, SQLite intact
        vm.GatewayBindAddress = "localhost";
        vm.GatewayPortText = portA.ToString();
        await vm.ApplyGatewaySettingsCommand.ExecuteAsync();
        Assert(vm.HasGatewayError && vm.GatewayErrorMessage.Contains("localhost", StringComparison.OrdinalIgnoreCase),
            $"ApplyGatewaySettingsCommand must surface friendly error for 'localhost', got '{vm.GatewayErrorMessage}'.");
        Assert(engine.Database.GetSetting("ws_bind_address") == "127.0.0.1", "SQLite must remain clean after VM invalid IP.");

        // 5b. Non-numeric port -> friendly error, no crash
        vm.GatewayBindAddress = "127.0.0.1";
        vm.GatewayPortText = "abc";
        await vm.ApplyGatewaySettingsCommand.ExecuteAsync();
        Assert(vm.HasGatewayError && vm.GatewayErrorMessage.Contains("abc", StringComparison.Ordinal),
            $"ApplyGatewaySettingsCommand must surface friendly error for non-numeric port, got '{vm.GatewayErrorMessage}'.");

        // 5c. Occupied port via VM command -> friendly error, rollback preserved, SQLite intact
        vm.GatewayBindAddress = "127.0.0.1";
        vm.GatewayPortText = occupiedPort.ToString();
        await vm.ApplyGatewaySettingsCommand.ExecuteAsync();
        Assert(vm.HasGatewayError && vm.GatewayErrorMessage.Contains(occupiedPort.ToString(), StringComparison.Ordinal),
            $"ApplyGatewaySettingsCommand must surface friendly error for occupied port {occupiedPort}, got '{vm.GatewayErrorMessage}'.");
        Assert(engine.Gateway.ActualPort == portA && engine.Database.GetSetting("ws_port") == portA.ToString(),
            "Occupied port via VM must keep rolled-back portA active and SQLite clean.");
        await AssertHealthAliveOnPortAsync(portA);

        // 5d. Valid new free port via VM command -> succeeds, clears error, persists to SQLite, serves /health
        int portB = AllocateFreeLoopbackPort();
        vm.GatewayBindAddress = "127.0.0.1";
        vm.GatewayPortText = portB.ToString();
        await vm.ApplyGatewaySettingsCommand.ExecuteAsync();
        Assert(!vm.HasGatewayError && engine.Gateway.ActualPort == portB,
            $"Valid port switch to {portB} must succeed and clear error (err='{vm.GatewayErrorMessage}').");
        Assert(engine.Database.GetSetting("ws_port") == portB.ToString(),
            "Successful port switch must persist new port to SQLite.");
        await AssertHealthAliveOnPortAsync(portB);
    }

    private static async Task TestDeviceGroupsManualMergeSplitAndCatalogModesAsync(
        AtcEngine engine,
        string realPluginsDir,
        string realLocalesDir)
    {
        // 1. Seed two separate endpoints for the same plugin and verify manual merge + persistence + split
        var p64 = engine.Catalog.Plugins["sim.x64_kb"];
        var epWired = new ChannelEndpoint
        {
            EndpointKey = "hid:0x3434:0x0101:merge_wired",
            Transport = TransportKind.Wired,
            Vid = "0x3434",
            Pid = "0x0101",
            Priority = TransportKind.Wired.GetPriority(),
            State = EndpointState.Active,
        };
        var ep24g = new ChannelEndpoint
        {
            EndpointKey = "hid:0x3434:0x0102:merge_24g",
            Transport = TransportKind.Dongle24G,
            Vid = "0x3434",
            Pid = "0x0102",
            Priority = TransportKind.Dongle24G.GetPriority(),
            State = EndpointState.Active,
        };

        await engine.Broker.ReconcileCandidatesAsync(
        [
            new DiscoveredEndpointCandidate(p64, p64.GetDeviceProfile(), epWired, "Sim KB Wired", "sim.x64_kb:wired:A", "lock:w", new()),
            new DiscoveredEndpointCandidate(p64, p64.GetDeviceProfile(), ep24g, "Sim KB 2.4G", "sim.x64_kb:24g:B", "lock:24", new()),
        ]);

        Assert(engine.Broker.GetDevice("sim.x64_kb:wired:A") is not null &&
               engine.Broker.GetDevice("sim.x64_kb:24g:B") is not null,
            "Both unmerged devices must exist before manual merge.");

        var merged = await engine.Broker.MergeLogicalDevicesAsync("sim.x64_kb:24g:B", "sim.x64_kb:wired:A");
        Assert(merged is not null && merged.Endpoints.Count == 2,
            $"Merged device must combine both endpoints (got {merged?.Endpoints.Count}).");
        Assert(engine.Broker.GetDevice("sim.x64_kb:24g:B") is null,
            "Source device must be removed after manual merge.");
        Assert(engine.Database.LoadManualEndpointMerges().ContainsKey("hid:0x3434:0x0102:merge_24g"),
            "Manual merge mapping must be persisted to SQLite.");

        // Re-reconcile with same two raw endpoints -> persisted merge mapping must keep them combined
        await engine.Broker.ReconcileCandidatesAsync(
        [
            new DiscoveredEndpointCandidate(p64, p64.GetDeviceProfile(), epWired, "Sim KB Wired", "sim.x64_kb:wired:A", "lock:w", new()),
            new DiscoveredEndpointCandidate(p64, p64.GetDeviceProfile(), ep24g, "Sim KB 2.4G", "sim.x64_kb:24g:B", "lock:24", new()),
        ]);
        Assert(engine.Broker.GetDevice("sim.x64_kb:24g:B") is null &&
               engine.Broker.GetDevice("sim.x64_kb:wired:A")?.Endpoints.Count == 2,
            "Persisted manual merge must keep both endpoints combined across discovery scans.");

        // Split back into two standalone devices
        var splitDevs = await engine.Broker.SplitLogicalDeviceAsync("sim.x64_kb:wired:A");
        Assert(splitDevs.Count == 1 &&
               engine.Broker.GetDevice("sim.x64_kb:wired:A")?.Endpoints.Count == 1 &&
               engine.Broker.GetDevice("sim.x64_kb:24g:B")?.Endpoints.Count == 1,
            "SplitLogicalDeviceAsync must restore the merged endpoint as a standalone device.");
        Assert(!engine.Database.LoadManualEndpointMerges().ContainsKey("hid:0x3434:0x0102:merge_24g"),
            "SplitLogicalDeviceAsync must delete the manual merge mapping from SQLite.");

        // 2. Verify Custom Device Groups CRUD + filtering + SQLite persistence
        var themeMgr = new ThemeManager("", engine.Database);
        var loc = new LocalizationService(realLocalesDir, engine.Database);
        using var vm = new MainViewModel(engine, themeMgr, loc);

        var grp = vm.CreateDeviceGroup("桌面外设");
        Assert(grp is not null && engine.Database.LoadDeviceGroups().Any(g => g.Name == "桌面外设"),
            "CreateDeviceGroup must persist to SQLite.");
        vm.AssignDeviceToGroup("sim.x64_kb:wired:A", grp!.Id);
        Assert(engine.Database.LoadDeviceGroupAssignments()["sim.x64_kb:wired:A"] == grp.Id,
            "AssignDeviceToGroup must persist to SQLite.");

        vm.SelectedDeviceGroup = vm.DeviceGroups.First(g => g.Id == grp.Id);
        Assert(vm.FilteredDevices.Count == 1 && vm.FilteredDevices[0].LogicalDeviceId == "sim.x64_kb:wired:A",
            "Selecting custom group must filter FilteredDevices accurately.");

        Assert(vm.RenameDeviceGroup(grp.Id, "核心外设"), "RenameDeviceGroup must succeed.");
        Assert(engine.Database.LoadDeviceGroups().Any(g => g.Id == grp.Id && g.Name == "核心外设"),
            "RenameDeviceGroup must persist updated name to SQLite.");

        Assert(vm.DeleteDeviceGroup(grp.Id), "DeleteDeviceGroup must succeed.");
        Assert(vm.SelectedDeviceGroup?.IsAllTab == true && !engine.Database.LoadDeviceGroups().Any(g => g.Id == grp.Id),
            "DeleteDeviceGroup must remove group from SQLite and return to All tab.");

        // 3. Verify Brand vs Plugin Master-Detail Catalog on real 3-plugin catalog
        var tempCatData = Path.Combine(Path.GetTempPath(), "atc_cat_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempCatData);
        try
        {
            var realPaths = new PortablePaths(AppContext.BaseDirectory, tempCatData, realPluginsDir, realLocalesDir);
            await using var catEng = new AtcEngine(realPaths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);
            using var catVm = new MainViewModel(catEng, new ThemeManager("", catEng.Database), new LocalizationService(realLocalesDir, catEng.Database));

            Assert(catVm.CatalogGroupingMode == CatalogGroupingMode.ByBrand && catVm.CatalogGroups.Count == 3,
                $"Expected 3 brand groups in ByBrand mode, got {catVm.CatalogGroups.Count}.");
            var ecoBrand = catVm.CatalogGroups.First(g => g.Key == "brand:ecoflow");
            Assert(ecoBrand.Plugins.Count == 1 && ecoBrand.Plugins[0].Models.Count == 3 && ecoBrand.Plugins[0].PluginWindows.Count == 1,
                "EcoFlow brand section must expose 3 models and 1 unified extension window on the plugin section.");

            catVm.CatalogGroupingMode = CatalogGroupingMode.ByPlugin;
            Assert(catVm.CatalogGroups.Count == 3 && catVm.CatalogGroups.All(g => g.Key.StartsWith("plugin:")),
                "ByPlugin mode must list each plugin individually.");

            catVm.CatalogSearchText = "IN9 PRO";
            Assert(catVm.CatalogGroups.Count == 1 && catVm.CatalogGroups[0].TotalModelCount == 1,
                "Catalog search filter must narrow both left master groups and right detail models.");
        }
        finally
        {
            try { Directory.Delete(tempCatData, recursive: true); } catch { }
        }
    }

    private static async Task TestControlPageRefactorAndTelemetryInteractionFixesAsync(
        string realPluginsDir,
        string realLocalesDir)
    {
        var tempData = Path.Combine(Path.GetTempPath(), "atc_ctrl_refactor_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempData);
        try
        {
            var paths = new PortablePaths(AppContext.BaseDirectory, tempData, realPluginsDir, realLocalesDir);
            await using var eng = new AtcEngine(paths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);

            var ecoPlugin = eng.Catalog.Plugins["ecoflow.delta3"];
            var inphicPlugin = eng.Catalog.Plugins["inphic.mouse"];
            var langtuPlugin = eng.Catalog.Plugins["langtu.l1"];

            // Seed all 3 real-plugin logical devices in Broker + SQLite
            var now = DateTimeOffset.UtcNow;
            var ecoDev = new LogicalDevice
            {
                LogicalDeviceId = "ecoflow.delta3:sn:T10ECO",
                PluginId = "ecoflow.delta3",
                DeviceProfileId = "delta3",
                DisplayName = "EcoFlow DELTA 3 T10",
                IsOnline = true,
                Status = DeviceStatus.Online,
                ActiveTransport = TransportKind.Ble,
                Capabilities = ecoPlugin.GetEffectiveCapabilities("delta3"),
                Controls = PluginCatalog.BuildControlsFromCapabilities(ecoPlugin.GetEffectiveCapabilities("delta3")),
                Config = new() { ["ac_output"] = true, ["ac_charge_watts"] = 300 },
                LastTelemetry = new TelemetrySnapshot
                {
                    BatteryPercent = 88,
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["ac_out_open"] = new() { Key = "ac_out_open", Value = true, UpdatedAtUtc = now },
                        ["ac_in_chg_pow_max"] = new() { Key = "ac_in_chg_pow_max", Value = 300, Unit = "W", UpdatedAtUtc = now },
                        ["battery_percent"] = new() { Key = "battery_percent", Value = 88, Unit = "%", UpdatedAtUtc = now },
                    },
                },
            };

            var inphicDev = new LogicalDevice
            {
                LogicalDeviceId = "inphic.mouse:hw:T10INPHIC",
                PluginId = "inphic.mouse",
                DeviceProfileId = "in9_pro",
                DisplayName = "INPHIC IN9 PRO T10",
                IsOnline = true,
                Status = DeviceStatus.Online,
                ActiveTransport = TransportKind.Dongle24G,
                Capabilities = inphicPlugin.GetEffectiveCapabilities("in9_pro"),
                Controls = PluginCatalog.BuildControlsFromCapabilities(inphicPlugin.GetEffectiveCapabilities("in9_pro")),
                Config = new() { ["dpi_stage_6"] = 26000, ["idle_sleep_min"] = 1.5, ["light_mode"] = "neon" },
                LastTelemetry = new TelemetrySnapshot
                {
                    BatteryPercent = 75,
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["battery_percent"] = new() { Key = "battery_percent", Value = 75, Unit = "%", UpdatedAtUtc = now },
                        ["polling_rate_hz"] = new() { Key = "polling_rate_hz", Value = 1000, Unit = "Hz", UpdatedAtUtc = now },
                    },
                },
            };

            var langtuDev = new LogicalDevice
            {
                LogicalDeviceId = "langtu.l1:sn:T10LANGTU",
                PluginId = "langtu.l1",
                DeviceProfileId = "l1_k600t",
                DisplayName = "LANGTU-L1 T10",
                IsOnline = true,
                Status = DeviceStatus.Online,
                ActiveTransport = TransportKind.Wired,
                Capabilities = langtuPlugin.GetEffectiveCapabilities("l1_k600t"),
                Controls = PluginCatalog.BuildControlsFromCapabilities(langtuPlugin.GetEffectiveCapabilities("l1_k600t")),
                Config = new() { ["light_mode"] = "ambilight", ["brightness"] = 5 },
                LastTelemetry = new TelemetrySnapshot
                {
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["brightness"] = new() { Key = "brightness", Value = 5, UpdatedAtUtc = now },
                        ["light_mode"] = new() { Key = "light_mode", Value = "ambilight", UpdatedAtUtc = now },
                    },
                },
            };

            eng.Database.UpsertLogicalDevice(ecoDev);
            eng.Database.UpsertLogicalDevice(inphicDev);
            eng.Database.UpsertLogicalDevice(langtuDev);

            // Re-open engine so Broker holds these persisted devices cleanly
            await using var eng2 = new AtcEngine(paths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);
            PluginWindowRegistry.RegisterFromPlugins(eng2.Catalog.Plugins.Values);
            var themeMgr = new ThemeManager("", eng2.Database);
            var loc = new LocalizationService(realLocalesDir, eng2.Database);
            using var vm = new MainViewModel(eng2, themeMgr, loc);

            // --- Issue #7: Plugin-declared tabs + default collapsed right drawer + Developer Mode ---
            Assert(!vm.IsTelemetryDrawerExpanded, "Right telemetry drawer must be collapsed by default.");
            Assert(vm.TelemetryDrawerArrowGlyph == "<", "Collapsed drawer handle arrow must point left (<).");
            vm.ToggleTelemetryDrawerCommand.Execute(null);
            Assert(vm.IsTelemetryDrawerExpanded && vm.TelemetryDrawerArrowGlyph == ">", "Expanded drawer handle arrow must point right (>).");
            vm.ToggleTelemetryDrawerCommand.Execute(null);
            Assert(!vm.IsTelemetryDrawerExpanded, "Drawer must collapse cleanly on second toggle.");

            Assert(!vm.IsDeveloperMode, "Developer mode must be disabled by default.");

            var ecoCard = vm.Devices.First(d => d.LogicalDeviceId == ecoDev.LogicalDeviceId);
            var inphicCard = vm.Devices.First(d => d.LogicalDeviceId == inphicDev.LogicalDeviceId);
            var langtuCard = vm.Devices.First(d => d.LogicalDeviceId == langtuDev.LogicalDeviceId);

            // EcoFlow: only power + account tabs when developer mode is off
            vm.SelectedDevice = ecoCard;
            var ecoTabIds = vm.SelectedDeviceTabs.Select(t => t.Id).ToList();
            Assert(ecoTabIds.SequenceEqual(["power", "account"]),
                $"EcoFlow tabs expected [power, account], got [{string.Join(", ", ecoTabIds)}].");
            Assert(!vm.HasHeaderPluginWindows, "EcoFlow account window is hosted in Account tab, not duplicated in header.");

            // INPHIC: basic + keymap + lighting tabs, controls properly partitioned
            vm.SelectedDevice = inphicCard;
            var inphicTabIds = vm.SelectedDeviceTabs.Select(t => t.Id).ToList();
            Assert(inphicTabIds.SequenceEqual(["basic", "keymap", "lighting"]),
                $"INPHIC tabs expected [basic, keymap, lighting], got [{string.Join(", ", inphicTabIds)}].");
            var inphicLightTab = vm.SelectedDeviceTabs.First(t => t.Id == "lighting");
            var inphicBasicTab = vm.SelectedDeviceTabs.First(t => t.Id == "basic");
            Assert(inphicLightTab.ShowRgbMatrix && inphicLightTab.Controls.Any(c => c.ControlId == "light_mode"),
                "INPHIC lighting tab must host light_mode and RGB Matrix.");
            Assert(inphicBasicTab.Controls.Any(c => c.ControlId == "dpi_stage_6") && !inphicBasicTab.Controls.Any(c => c.ControlId == "light_mode"),
                "INPHIC basic tab must host DPI controls without duplicating lighting controls.");

            // LANGTU: lighting + keymap + basic tabs
            vm.SelectedDevice = langtuCard;
            var langtuTabIds = vm.SelectedDeviceTabs.Select(t => t.Id).ToList();
            Assert(langtuTabIds.SequenceEqual(["lighting", "keymap", "basic"]),
                $"LANGTU tabs expected [lighting, keymap, basic], got [{string.Join(", ", langtuTabIds)}].");

            // Enabling Developer Mode appends debug tab and persists to SQLite
            vm.IsDeveloperMode = true;
            Assert(eng2.Database.GetSetting("developer_mode") == "true", "Developer mode must persist to SQLite.");
            Assert(vm.SelectedDeviceTabs.Any(t => t.Id == "debug" && t.IsDebugKind), "Enabling developer mode must append debug tab.");
            vm.IsDeveloperMode = false;
            Assert(!vm.SelectedDeviceTabs.Any(t => t.IsDebugKind), "Disabling developer mode must hide debug tab.");

            // --- Issue #13: Slider tick alignment & F0 integer formatting ---
            vm.SelectedDevice = inphicCard;
            var dpi6 = vm.SelectedDeviceControls.First(c => c.ControlId == "dpi_stage_6");
            Assert(dpi6.IsIntegerStep && Math.Abs(dpi6.Step - 1.0) < 1e-9, "Integer DPI control must have integer Step=1.");
            Assert(dpi6.FormattedNumericValue == "26000", $"DPI 6 formatted value expected '26000', got '{dpi6.FormattedNumericValue}'.");
            dpi6.NumericValue = 12345.67;
            Assert(Math.Abs(dpi6.NumericValue - 12346) < 1e-6 && dpi6.FormattedNumericValue == "12346",
                $"Integer slider must snap and format F0 (got val={dpi6.NumericValue}, fmt='{dpi6.FormattedNumericValue}').");

            var idleSleep = vm.SelectedDeviceControls.First(c => c.ControlId == "idle_sleep_min");
            Assert(!idleSleep.IsIntegerStep && Math.Abs(idleSleep.Step - 0.1) < 1e-9, "Float control must preserve decimal Step=0.1.");
            Assert(idleSleep.FormattedNumericValue == "1.5", $"Float control formatted value expected '1.5', got '{idleSleep.FormattedNumericValue}'.");

            // --- Issue #12: Dirty guard for ControlItemViewModel & RawConfigJson ---
            vm.SelectedDevice = ecoCard;
            var acWatts = vm.SelectedDeviceControls.First(c => c.ControlId == "ac_charge_watts");
            var acToggle = vm.SelectedDeviceControls.First(c => c.ControlId == "ac_output");
            Assert(!acWatts.IsDirty && !acToggle.IsDirty && !vm.HasDirtyControls, "Freshly loaded controls must start clean.");

            acWatts.NumericValue = 900;
            Assert(acWatts.IsDirty && vm.HasDirtyControls && vm.DirtyControlsCount == 1,
                "Editing slider must mark control dirty.");

            // Passive telemetry arrives with old/different values -> dirty control must NOT be overwritten, clean control MUST update!
            eng2.Broker.UpdateDeviceProfileAndStatus(
                ecoDev.LogicalDeviceId,
                DeviceStatus.Online,
                telemetry: new TelemetrySnapshot
                {
                    BatteryPercent = 87,
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["ac_out_open"] = new() { Key = "ac_out_open", Value = false, UpdatedAtUtc = now.AddSeconds(5) },
                        ["ac_in_chg_pow_max"] = new() { Key = "ac_in_chg_pow_max", Value = 400, Unit = "W", UpdatedAtUtc = now.AddSeconds(5) },
                        ["battery_percent"] = new() { Key = "battery_percent", Value = 87, Unit = "%", UpdatedAtUtc = now.AddSeconds(5) },
                    },
                });
            Assert(Math.Abs(acWatts.NumericValue - 900) < 1e-6 && acWatts.IsDirty,
                $"Passive telemetry must NOT overwrite dirty slider (got {acWatts.NumericValue}).");
            Assert(acToggle.BoolValue == false && !acToggle.IsDirty,
                "Passive telemetry must still update clean toggle controls.");

            // RawConfigJson dirty guard
            Assert(!vm.IsRawConfigDirty, "Initial RawConfigJson must be clean.");
            var editedJson = "{\n  \"ac_output\": true,\n  \"custom_edit\": 123\n}";
            vm.RawConfigJson = editedJson;
            Assert(vm.IsRawConfigDirty, "Editing RawConfigJson must mark IsRawConfigDirty=true.");
            eng2.Broker.UpdateDeviceConfig(ecoDev.LogicalDeviceId, new Dictionary<string, object?> { ["passive_key"] = 99 }, merge: true);
            Assert(vm.RawConfigJson == editedJson && vm.IsRawConfigDirty,
                "Passive DeviceUpdated must NOT overwrite dirty RawConfigJson.");

            // Manual reload clears RawConfigJson dirty flag
            vm.ReloadRawConfigCommand.Execute(null);
            Assert(!vm.IsRawConfigDirty && vm.RawConfigJson.Contains("passive_key"),
                "Manual ReloadRawConfigCommand must clear dirty flag and reload SQLite config.");

            // MarkClean (apply) or force sync clears dirty control flag
            acWatts.MarkClean();
            Assert(!acWatts.IsDirty, "MarkClean must clear control dirty flag.");
            acWatts.SyncFromHardware(400, force: true);
            Assert(Math.Abs(acWatts.NumericValue - 400) < 1e-6 && !acWatts.IsDirty, "Force hardware sync must apply value and clear dirty flag.");

            // --- Issue #14: In-place MetricRowViewModel updates without CollectionChanged Reset ---
            var battRowRef = vm.SelectedDeviceMetrics.First(m => m.Key == "battery_percent");
            int resetEvents = 0;
            int valueChangedEvents = 0;
            vm.SelectedDeviceMetrics.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resetEvents++;
            };
            battRowRef.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MetricRowViewModel.ValueWithUnit)) valueChangedEvents++;
            };

            eng2.Broker.UpdateDeviceProfileAndStatus(
                ecoDev.LogicalDeviceId,
                DeviceStatus.Online,
                telemetry: new TelemetrySnapshot
                {
                    BatteryPercent = 86,
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["ac_out_open"] = new() { Key = "ac_out_open", Value = false, UpdatedAtUtc = now.AddSeconds(12) },
                        ["ac_in_chg_pow_max"] = new() { Key = "ac_in_chg_pow_max", Value = 450, Unit = "W", UpdatedAtUtc = now.AddSeconds(12) },
                        ["battery_percent"] = new() { Key = "battery_percent", Value = 86, Unit = "%", UpdatedAtUtc = now.AddSeconds(12) },
                    },
                });
            Assert(resetEvents == 0, $"In-place telemetry update must trigger 0 Reset events, got {resetEvents}.");
            Assert(ReferenceEquals(battRowRef, vm.SelectedDeviceMetrics.First(m => m.Key == "battery_percent")),
                "MetricRowViewModel instance identity must be preserved across telemetry updates.");
            Assert(battRowRef.ValueWithUnit == "86 %" && valueChangedEvents > 0,
                $"MetricRowViewModel must update in-place and notify ValueWithUnit (got '{battRowRef.ValueWithUnit}').");

            // --- Issue #15: Keymap & Macro SQLite persistence & round-trip restore ---
            vm.SelectedDevice = langtuCard;
            var (ltKeys, ltActs, _) = KeymapBindingViewModel.GetPresetsForPlugin("langtu.l1");
            var customRows = new List<KeymapBindingViewModel>
            {
                new("F3", "keycode", "F9", ltKeys, ltActs, _ => { }),
                new("W", "macro", "", ltKeys, ltActs, _ => { }, repeatTimes: 4, macroStepsText: "Q:15, E:25, Space:40"),
            };
            var serializedKeymap = KeymapBindingViewModel.SerializeBindings(customRows);
            eng2.Broker.UpdateDeviceConfig(langtuDev.LogicalDeviceId, new Dictionary<string, object?> { ["keymap_bindings"] = serializedKeymap }, merge: true);

            // Switch away to EcoFlow and switch back to LANGTU -> must restore persisted custom keymap & macro!
            vm.SelectedDevice = ecoCard;
            vm.SelectedDevice = langtuCard;
            Assert(vm.KeymapBindings.Count == 2, $"Expected 2 restored keymap rows, got {vm.KeymapBindings.Count}.");
            Assert(vm.KeymapBindings[0].KeyId == "F3" && vm.KeymapBindings[0].ActionType == "keycode" && vm.KeymapBindings[0].Value == "F9",
                "Restored single-key remap mismatch.");
            Assert(vm.KeymapBindings[1].KeyId == "W" && vm.KeymapBindings[1].IsMacro && vm.KeymapBindings[1].RepeatTimes == 4 && vm.KeymapBindings[1].MacroStepsText == "Q:15, E:25, Space:40",
                $"Restored macro binding mismatch: key={vm.KeymapBindings[1].KeyId}, repeat={vm.KeymapBindings[1].RepeatTimes}, steps='{vm.KeymapBindings[1].MacroStepsText}'.");

            // Full SQLite cold-reload round-trip (JsonElement deserialization path)
            await using var eng3 = new AtcEngine(paths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);
            using var vm3 = new MainViewModel(eng3, new ThemeManager("", eng3.Database), new LocalizationService(realLocalesDir, eng3.Database));
            vm3.SelectedDevice = vm3.Devices.First(d => d.LogicalDeviceId == langtuDev.LogicalDeviceId);
            Assert(vm3.KeymapBindings.Count == 2 &&
                   vm3.KeymapBindings[1].IsMacro &&
                   vm3.KeymapBindings[1].RepeatTimes == 4 &&
                   vm3.KeymapBindings[1].MacroStepsText == "Q:15, E:25, Space:40",
                "SQLite cold reload must restore persisted keymap_bindings (JsonElement) accurately.");
        }
        finally
        {
            try { Directory.Delete(tempData, recursive: true); } catch { }
        }
    }

    private static async Task TestAutomationUpgradeSettingsExpansionAndLiveSyncAsync(
        AtcEngine liveEngine,
        int liveWsPort,
        string realPluginsDir,
        string realLocalesDir)
    {
        DesktopPreferencesService.AllowRegistryWrites = false;

        // 1. Live WebSocketGateway.ClientCountChanged -> MainViewModel.GatewayClientSummary sync (#16)
        var liveTheme = new ThemeManager("", liveEngine.Database);
        var liveLoc = new LocalizationService(realLocalesDir, liveEngine.Database);
        using (var liveVm = new MainViewModel(liveEngine, liveTheme, liveLoc))
        {
            int countChangedHits = 0;
            void OnWsCount(int _) => countChangedHits++;
            liveEngine.Gateway.ClientCountChanged += OnWsCount;
            try
            {
                Assert(liveVm.GatewayClientSummary.Contains("WS: 0"), $"Expected initial WS: 0, got '{liveVm.GatewayClientSummary}'.");
                int activePort = liveEngine.Gateway.ActualPort > 0 ? liveEngine.Gateway.ActualPort : liveWsPort;
                using (var ws = CreateLoopbackClient())
                {
                    ws.Options.SetRequestHeader("Authorization", $"Bearer {liveEngine.GatewayOptions.Token}");
                    await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{activePort}/ws"), CancellationToken.None);
                    _ = await ReceiveTextAsync(ws);
                    Assert(liveEngine.Gateway.ClientCount == 1 && countChangedHits >= 1,
                        $"ClientCountChanged must fire on WS connect (count={liveEngine.Gateway.ClientCount}, hits={countChangedHits}).");
                    Assert(liveVm.GatewayClientSummary.Contains("WS: 1"),
                        $"GatewayClientSummary must live-update to WS: 1, got '{liveVm.GatewayClientSummary}'.");

                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
                }

                for (int i = 0; i < 30 && liveEngine.Gateway.ClientCount > 0; i++)
                {
                    await Task.Delay(50);
                }
                Assert(liveEngine.Gateway.ClientCount == 0 && liveVm.GatewayClientSummary.Contains("WS: 0"),
                    $"GatewayClientSummary must return to WS: 0 after disconnect, got '{liveVm.GatewayClientSummary}'.");
            }
            finally
            {
                liveEngine.Gateway.ClientCountChanged -= OnWsCount;
            }
        }

        // 2. Isolated environment for Automation (#10), Settings/Gateway switch/Backdrops (#11), i18n & ThemeChanged (#16)
        var tempData = Path.Combine(Path.GetTempPath(), "atc_t11_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempData);
        try
        {
            var paths = new PortablePaths(AppContext.BaseDirectory, tempData, realPluginsDir, realLocalesDir);
            await using var eng = new AtcEngine(paths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);
            await eng.StartAsync();
            Assert(eng.Gateway.IsListening && eng.Gateway.ActualPort > 0, "Gateway must start listening when enabled by default.");

            // Seed EcoFlow + LANGTU devices
            var ecoPlugin = eng.Catalog.Plugins["ecoflow.delta3"];
            var langtuPlugin = eng.Catalog.Plugins["langtu.l1"];
            var now = DateTimeOffset.UtcNow;

            var ecoDev = new LogicalDevice
            {
                LogicalDeviceId = "ecoflow.delta3:sn:T11ECO",
                PluginId = "ecoflow.delta3",
                DeviceProfileId = "delta3",
                DisplayName = "EcoFlow DELTA 3",
                IsOnline = true,
                Status = DeviceStatus.Online,
                ActiveTransport = TransportKind.Ble,
                LastRefreshedUtc = now,
                Capabilities = ecoPlugin.GetEffectiveCapabilities("delta3"),
                Controls = PluginCatalog.BuildControlsFromCapabilities(ecoPlugin.GetEffectiveCapabilities("delta3")),
                LastTelemetry = new TelemetrySnapshot
                {
                    BatteryPercent = 18,
                    Charging = false,
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["battery_percent"] = new() { Key = "battery_percent", Value = 18, Unit = "%", UpdatedAtUtc = now },
                        ["charging"] = new() { Key = "charging", Value = false, UpdatedAtUtc = now },
                    },
                },
            };
            var langtuDev = new LogicalDevice
            {
                LogicalDeviceId = "langtu.l1:sn:T11LT",
                PluginId = "langtu.l1",
                DeviceProfileId = "l1_k600t",
                DisplayName = "LANGTU-L1 (K600T)",
                IsOnline = true,
                Status = DeviceStatus.Online,
                ActiveTransport = TransportKind.Wired,
                LastRefreshedUtc = now,
                Capabilities = langtuPlugin.GetEffectiveCapabilities("l1_k600t"),
                Controls = PluginCatalog.BuildControlsFromCapabilities(langtuPlugin.GetEffectiveCapabilities("l1_k600t")),
                LastTelemetry = new TelemetrySnapshot
                {
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["brightness"] = new() { Key = "brightness", Value = 5, UpdatedAtUtc = now },
                    },
                },
            };
            eng.Database.UpsertLogicalDevice(ecoDev);
            eng.Database.UpsertLogicalDevice(langtuDev);

            await using var eng2 = new AtcEngine(paths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);
            await eng2.StartAsync();
            var themeMgr = new ThemeManager("", eng2.Database);
            themeMgr.ApplyTheme(ThemeManager.DarkThemeId, persist: false);
            var loc = new LocalizationService(realLocalesDir, eng2.Database);
            loc.SetLocale("zh_CN", persist: false);
            using var vm = new MainViewModel(eng2, themeMgr, loc);

            // --- #16: ThemeManager.ThemeChanged syncs MainViewModel.IsDarkTheme ---
            Assert(vm.IsDarkTheme, "Initial IsDarkTheme must be true.");
            themeMgr.ApplyTheme(ThemeManager.LightThemeId, persist: false);
            Assert(!vm.IsDarkTheme, "ThemeManager.ThemeChanged must sync IsDarkTheme to false (Tray -> Settings sync).");
            themeMgr.ApplyTheme(ThemeManager.DarkThemeId, persist: false);
            Assert(vm.IsDarkTheme, "ThemeManager.ThemeChanged must sync IsDarkTheme back to true.");

            // --- #10: Automation cascading device -> metric + control action + Edit rule preserving Id & resetting debounce ---
            vm.NewRuleName = "低电量自动调暗键盘";
            vm.NewRuleDeviceId = ecoDev.LogicalDeviceId;
            var battOpt = vm.AutomationTriggerMetrics.FirstOrDefault(m => m.MetricKey == "battery_percent");
            Assert(battOpt is not null && battOpt.FullDisplayLabel.Contains(":电池电量", StringComparison.Ordinal),
                $"Metric dropdown must format as 'DeviceName:MetricName', got '{battOpt?.FullDisplayLabel}'.");
            vm.NewRuleMetricKey = "battery_percent";
            vm.NewRuleOperator = ComparisonOp.Lte;
            vm.NewRuleThreshold = 25;
            vm.NewRuleSustained = 0;
            vm.NewRuleHysteresis = 5;
            vm.NewRuleCooldownSec = 300;
            vm.SelectedRulePreconditionId = "not_charging";
            vm.SelectedRuleActionKind = ActionKind.SetDeviceControl;
            vm.SelectedActionTargetDeviceId = langtuDev.LogicalDeviceId;
            var brightCtrl = vm.AutomationActionControls.FirstOrDefault(c => c.ControlId == "brightness");
            Assert(brightCtrl is not null && brightCtrl.Kind == ControlKind.Slider,
                "Selecting LANGTU target device must load localized brightness control.");
            vm.SelectedActionTargetControl = brightCtrl;
            vm.ActionControlNumericValue = 1;
            vm.SaveAutomationRule();

            Assert(vm.AutomationRules.Count == 1, $"Expected 1 automation rule, got {vm.AutomationRules.Count}.");
            var createdRule = vm.AutomationRules[0].Model;
            string originalId = createdRule.Id;
            Assert(createdRule.Conditions.Count == 1 && createdRule.Conditions[0].Field == "charging" && createdRule.Conditions[0].ExpectedValue == "false",
                "Precondition 'not_charging' must serialize to charging=false.");
            Assert(createdRule.Actions[0].Kind == ActionKind.SetDeviceControl &&
                   createdRule.Actions[0].TargetDeviceId == langtuDev.LogicalDeviceId &&
                   createdRule.Actions[0].ControlId == "brightness",
                "SetDeviceControl action must target LANGTU brightness.");

            // Trigger once to enter disarmed/cooldown state, then Edit rule -> verify Id preserved & debounce reset allows re-fire!
            int execHits = 0;
            eng2.Automation.ExecuteControlAsync = (_, _, _) => { execHits++; return Task.CompletedTask; };
            await eng2.Automation.OnTelemetryUpdatedAsync(ecoDev, ecoDev.LastTelemetry!);
            Assert(execHits == 1, $"First threshold match must fire once (got {execHits}).");
            await eng2.Automation.OnTelemetryUpdatedAsync(ecoDev, ecoDev.LastTelemetry!);
            Assert(execHits == 1, $"Second immediate evaluation must stay debounced (got {execHits}).");

            // Edit rule via EditCommand -> update threshold & name -> Save -> state must reset!
            vm.AutomationRules[0].EditCommand.Execute(null);
            Assert(vm.IsEditingRule && vm.EditingRuleId == originalId, "EditCommand must enter edit mode with original rule Id.");
            vm.NewRuleName = "低电量调暗键盘 (已修改)";
            vm.NewRuleThreshold = 20;
            vm.SaveAutomationRule();
            Assert(!vm.IsEditingRule && vm.AutomationRules.Count == 1 && vm.AutomationRules[0].Id == originalId && vm.AutomationRules[0].Name == "低电量调暗键盘 (已修改)",
                "Saving edited rule must preserve Id and update rule in-place.");

            await eng2.Automation.OnTelemetryUpdatedAsync(ecoDev, ecoDev.LastTelemetry!);
            Assert(execHits == 2, $"Editing and saving rule must reset runtime debounce state so rule re-evaluates immediately (got {execHits}).");

            // Execution log local time check
            var sampleRec = new AutomationExecutionRecord { ExecutedAtUtc = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero) };
            Assert(sampleRec.LocalExecutedTimeText == sampleRec.ExecutedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                $"LocalExecutedTimeText must format local time, got '{sampleRec.LocalExecutedTimeText}'.");

            // --- #11: Gateway master enable switch + Backdrop styles + Desktop settings persistence ---
            await vm.SetGatewayEnabledAsync(false);
            Assert(!vm.IsGatewayEnabled && !eng2.Gateway.IsListening && eng2.Gateway.ActualPort == 0,
                "Disabling gateway switch must stop listening immediately.");
            Assert(eng2.Database.GetSetting("ws_enabled") == "false", "ws_enabled=false must persist to SQLite.");
            Assert(vm.GatewayClientSummary == loc["status.gateway_disabled"],
                $"Disabled gateway summary mismatch: '{vm.GatewayClientSummary}'.");

            // Cold-start new engine with ws_enabled=false -> must NOT bind a port on StartAsync!
            await using (var engDisabled = new AtcEngine(paths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true))
            {
                await engDisabled.StartAsync();
                Assert(!engDisabled.GatewayOptions.Enabled && !engDisabled.Gateway.IsListening && engDisabled.Gateway.ActualPort == 0,
                    "Cold-started AtcEngine must stay un-bound when ws_enabled=false.");
            }

            // Re-enable gateway
            await vm.SetGatewayEnabledAsync(true);
            Assert(vm.IsGatewayEnabled && eng2.Gateway.IsListening && eng2.Gateway.ActualPort > 0,
                "Re-enabling gateway must resume listening.");

            // Backdrop styles & custom image persistence
            vm.SelectedBackdropStyle = ThemeManager.BackdropCustomImage;
            vm.BackgroundImagePath = @"C:\demo\wallpaper.png";
            vm.BackgroundImageOpacity = 0.55;
            vm.BackgroundOverlayDim = 0.30;
            var reloadedTheme = new ThemeManager("", eng2.Database);
            Assert(reloadedTheme.BackdropStyle == ThemeManager.BackdropCustomImage &&
                   reloadedTheme.BackgroundImagePath == @"C:\demo\wallpaper.png" &&
                   Math.Abs(reloadedTheme.BackgroundImageOpacity - 0.55) < 0.01 &&
                   Math.Abs(reloadedTheme.BackgroundOverlayDim - 0.30) < 0.01,
                "Custom background backdrop settings must persist and reload from SQLite.");

            // Desktop preferences persistence + live poll interval update
            vm.LaunchAtStartup = true;
            vm.StartMinimizedToTray = true;
            vm.SelectedCloseBehavior = "exit";
            vm.SelectedPollIntervalSec = 10.0;
            Assert(eng2.Database.GetSetting("launch_at_startup") == "true" &&
                   eng2.Database.GetSetting("start_minimized_to_tray") == "true" &&
                   eng2.Database.GetSetting("close_window_behavior") == "exit" &&
                   Math.Abs(eng2.Broker.PollInterval.TotalSeconds - 10.0) < 0.01,
                "Desktop settings must persist to SQLite and apply poll interval live.");

            // --- #16: Full en_US localization check (zero residual Chinese on DeviceCard / Automation / Gateway) ---
            vm.SelectedLocale = "en_US";
            var ecoCard = vm.Devices.First(d => d.LogicalDeviceId == ecoDev.LogicalDeviceId);
            static bool HasCjk(string s) => s.Any(ch => ch >= '\u4e00' && ch <= '\u9fff');
            Assert(!HasCjk(ecoCard.BatterySummary) && !HasCjk(ecoCard.LastRefreshedText) && !HasCjk(ecoCard.RefreshButtonLabel),
                $"DeviceCardViewModel must have zero CJK in en_US: batt='{ecoCard.BatterySummary}', ref='{ecoCard.LastRefreshedText}', btn='{ecoCard.RefreshButtonLabel}'.");
            Assert(!HasCjk(vm.PluginCountSummary) && !HasCjk(vm.InstancesSummaryText) && !HasCjk(vm.GatewayClientSummary),
                $"MainViewModel summaries must have zero CJK in en_US: plug='{vm.PluginCountSummary}', inst='{vm.InstancesSummaryText}', gw='{vm.GatewayClientSummary}'.");
            Assert(!HasCjk(vm.AutomationOperatorOptions[0].DisplayName) && !HasCjk(vm.AutomationActionKindOptions[0].DisplayName),
                "Automation builder dropdown options must localize cleanly in en_US.");
        }
        finally
        {
            try { Directory.Delete(tempData, recursive: true); } catch { }
        }
    }

    private static async Task TestStrictDeviceBindingAndBleHostActiveCheckerAsync(
        AtcEngine liveEngine,
        string realPluginsDir,
        string realLocalesDir)
    {
        // --- Issue #5A: Verify AtcEngine wires Broker.IsHostActiveChecker to Scheduler.IsDeviceActive ---
        Assert(liveEngine.Broker.IsHostActiveChecker is not null,
            "AtcEngine.WireInternalEvents must wire DeviceBroker.IsHostActiveChecker.");
        Assert(liveEngine.Broker.IsHostActiveChecker!("sim.x64_kb:wired:A"),
            "IsHostActiveChecker must return true for running & Online host instance.");
        Assert(!liveEngine.Broker.IsHostActiveChecker!("nonexistent:device:id"),
            "IsHostActiveChecker must return false for unknown/inactive device.");

        var tempData = Path.Combine(Path.GetTempPath(), "atc_t12_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempData);
        try
        {
            var paths = new PortablePaths(AppContext.BaseDirectory, tempData, realPluginsDir, realLocalesDir);
            await using var eng = new AtcEngine(paths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);

            // --- Issue #4A: SaveRule must reject wildcard "*" or empty DeviceId & "*" control target ---
            bool rejectedWildcardTrigger = false;
            try
            {
                eng.Automation.SaveRule(new AutomationRule
                {
                    Id = "bad_wildcard_rule",
                    Name = "Bad Wildcard",
                    Enabled = true,
                    Trigger = new AutomationTrigger { DeviceId = "*", MetricKey = "battery_percent", Operator = ComparisonOp.Lte, Threshold = 20 },
                    Actions = [new AutomationAction { Kind = ActionKind.Notify, NotificationTitle = "X" }],
                });
            }
            catch (ArgumentException) { rejectedWildcardTrigger = true; }
            Assert(rejectedWildcardTrigger, "AutomationEngine.SaveRule must reject '*' wildcard Trigger.DeviceId.");

            bool rejectedEmptyTrigger = false;
            try
            {
                eng.Automation.SaveRule(new AutomationRule
                {
                    Id = "bad_empty_rule",
                    Name = "Bad Empty",
                    Enabled = true,
                    Trigger = new AutomationTrigger { DeviceId = "   ", MetricKey = "battery_percent", Operator = ComparisonOp.Lte, Threshold = 20 },
                    Actions = [new AutomationAction { Kind = ActionKind.Notify, NotificationTitle = "X" }],
                });
            }
            catch (ArgumentException) { rejectedEmptyTrigger = true; }
            Assert(rejectedEmptyTrigger, "AutomationEngine.SaveRule must reject empty Trigger.DeviceId.");

            bool rejectedWildcardAction = false;
            try
            {
                eng.Automation.SaveRule(new AutomationRule
                {
                    Id = "bad_wildcard_action",
                    Name = "Bad Control Action",
                    Enabled = true,
                    Trigger = new AutomationTrigger { DeviceId = "ecoflow.delta3:sn:T12", DeviceName = "EcoFlow DELTA 3", MetricKey = "battery_percent", Operator = ComparisonOp.Lte, Threshold = 20 },
                    Actions = [new AutomationAction { Kind = ActionKind.SetDeviceControl, TargetDeviceId = "*", Capability = "lighting", ControlId = "brightness" }],
                });
            }
            catch (ArgumentException) { rejectedWildcardAction = true; }
            Assert(rejectedWildcardAction, "AutomationEngine.SaveRule must reject '*' wildcard Action.TargetDeviceId.");

            // --- Issue #4B: Strict DeviceName:MetricKey isolation between EcoFlow, Mouse, and Keyboard ---
            var now = DateTimeOffset.UtcNow;
            var ecoPlugin = eng.Catalog.Plugins["ecoflow.delta3"];
            var inphicPlugin = eng.Catalog.Plugins["inphic.mouse"];
            var langtuPlugin = eng.Catalog.Plugins["langtu.l1"];

            var ecoDev = new LogicalDevice
            {
                LogicalDeviceId = "ecoflow.delta3:sn:T12ECO",
                PluginId = "ecoflow.delta3",
                DeviceProfileId = "delta3",
                DisplayName = "EcoFlow DELTA 3",
                IsOnline = true,
                Status = DeviceStatus.Online,
                ActiveTransport = TransportKind.Ble,
                Capabilities = ecoPlugin.GetEffectiveCapabilities("delta3"),
                Controls = PluginCatalog.BuildControlsFromCapabilities(ecoPlugin.GetEffectiveCapabilities("delta3")),
                LastTelemetry = new TelemetrySnapshot
                {
                    BatteryPercent = 95,
                    Charging = false,
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["battery_percent"] = new() { Key = "battery_percent", Value = 95, Unit = "%", UpdatedAtUtc = now },
                        ["charging"] = new() { Key = "charging", Value = false, UpdatedAtUtc = now },
                    },
                },
            };
            var mouseDev = new LogicalDevice
            {
                LogicalDeviceId = "inphic.mouse:hw:T12MOUSE",
                PluginId = "inphic.mouse",
                DeviceProfileId = "in9_pro",
                DisplayName = "INPHIC IN9 PRO",
                IsOnline = true,
                Status = DeviceStatus.Online,
                ActiveTransport = TransportKind.Dongle24G,
                Capabilities = inphicPlugin.GetEffectiveCapabilities("in9_pro"),
                Controls = PluginCatalog.BuildControlsFromCapabilities(inphicPlugin.GetEffectiveCapabilities("in9_pro")),
                LastTelemetry = new TelemetrySnapshot
                {
                    BatteryPercent = 5,
                    Charging = false,
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["battery_percent"] = new() { Key = "battery_percent", Value = 5, Unit = "%", UpdatedAtUtc = now },
                        ["charging"] = new() { Key = "charging", Value = false, UpdatedAtUtc = now },
                    },
                },
            };
            var kbDev = new LogicalDevice
            {
                LogicalDeviceId = "langtu.l1:sn:T12KB",
                PluginId = "langtu.l1",
                DeviceProfileId = "l1_k600t",
                DisplayName = "LANGTU-L1 (K600T)",
                IsOnline = true,
                Status = DeviceStatus.Online,
                ActiveTransport = TransportKind.Wired,
                Capabilities = langtuPlugin.GetEffectiveCapabilities("l1_k600t"),
                Controls = PluginCatalog.BuildControlsFromCapabilities(langtuPlugin.GetEffectiveCapabilities("l1_k600t")),
                LastTelemetry = new TelemetrySnapshot
                {
                    BatteryPercent = 8,
                    Charging = false,
                    Metrics = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["battery_percent"] = new() { Key = "battery_percent", Value = 8, Unit = "%", UpdatedAtUtc = now },
                        ["charging"] = new() { Key = "charging", Value = false, UpdatedAtUtc = now },
                    },
                },
            };

            eng.Database.UpsertLogicalDevice(ecoDev);
            eng.Database.UpsertLogicalDevice(mouseDev);
            eng.Database.UpsertLogicalDevice(kbDev);

            // Seed a legacy "*" wildcard rule directly into SQLite (simulating upgrade from older version)
            eng.Database.UpsertAutomationRule(new AutomationRule
            {
                Id = "legacy_wildcard_ups",
                Name = "Legacy Wildcard UPS Rule",
                Enabled = true,
                Trigger = new AutomationTrigger { DeviceId = "*", MetricKey = "battery_percent", Operator = ComparisonOp.Lte, Threshold = 20 },
                Actions = [new AutomationAction { Kind = ActionKind.Notify, NotificationTitle = "Legacy" }],
                SustainedSeconds = 0,
                CooldownSeconds = 0,
            });

            // Reload engine -> legacy "*" rule MUST be auto-disabled in memory AND persisted in SQLite!
            await using var eng2 = new AtcEngine(paths, startDiscoveryLoop: false, hidEnumeratorOverride: () => [], overrideGatewayPort: 0, dryRunPower: true);
            var loadedLegacy = eng2.Automation.GetRules().FirstOrDefault(r => r.Id == "legacy_wildcard_ups");
            Assert(loadedLegacy is not null && !loadedLegacy.Enabled,
                "Legacy '*' rule loaded from SQLite must be automatically disabled.");
            Assert(eng2.Database.LoadAutomationRules().First(r => r.Id == "legacy_wildcard_ups").Enabled == false,
                "Auto-disabled legacy '*' rule state must be persisted back to SQLite.");

            // Verify MainViewModel exposes NO "*" device option and flags legacy rule as requiring binding
            var loc = new LocalizationService(realLocalesDir, eng2.Database);
            using var vm = new MainViewModel(eng2, new ThemeManager("", eng2.Database), loc);
            Assert(!vm.AutomationTriggerDevices.Any(d => d.DeviceId == "*"),
                "AutomationTriggerDevices must never contain '*' wildcard option.");
            var legacyVm = vm.AutomationRules.First(r => r.Id == "legacy_wildcard_ups");
            Assert(legacyVm.RequiresDeviceBinding && !legacyVm.CanToggleEnabled,
                "Legacy '*' rule VM must indicate RequiresDeviceBinding and block toggling.");

            // Create concrete EcoFlow-bound rule via ViewModel
            vm.NewRuleName = "EcoFlow 专属低电量告警";
            vm.NewRuleDeviceId = ecoDev.LogicalDeviceId;
            vm.NewRuleMetricKey = "battery_percent";
            vm.NewRuleOperator = ComparisonOp.Lte;
            vm.NewRuleThreshold = 20;
            vm.NewRuleSustained = 0;
            vm.NewRuleCooldownSec = 0;
            vm.SelectedRulePreconditionId = "not_charging";
            vm.SelectedRuleActionKind = ActionKind.Notify;
            vm.NewRuleNotifyTitle = "EcoFlow Low";
            vm.SaveAutomationRule();

            var ecoRule = eng2.Automation.GetRules().First(r => r.Name == "EcoFlow 专属低电量告警");
            Assert(ecoRule.Trigger.DeviceId == ecoDev.LogicalDeviceId &&
                   ecoRule.Trigger.MetricBinding == $"{vm.Devices.First(d => d.LogicalDeviceId == ecoDev.LogicalDeviceId).DisplayName}:battery_percent",
                $"Rule must bind canonically as 'DeviceName:battery_percent', got '{ecoRule.Trigger.MetricBinding}'.");

            // Verify plugin localization on device card, status, transport, and enum dropdown options
            var ecoCard12 = vm.Devices.First(d => d.LogicalDeviceId == ecoDev.LogicalDeviceId);
            Assert(ecoCard12.DisplayName.Contains("正浩", StringComparison.Ordinal) &&
                   ecoCard12.StatusText == "离线" &&
                   ecoCard12.ActiveTransportText == "蓝牙 BLE",
                $"zh_CN device card must localize name/status/transport, got name='{ecoCard12.DisplayName}', status='{ecoCard12.StatusText}', transport='{ecoCard12.ActiveTransportText}'.");
            vm.SelectedDevice = vm.Devices.First(d => d.LogicalDeviceId == kbDev.LogicalDeviceId);
            var lightModeCtrl = vm.SelectedDeviceControls.FirstOrDefault(c => c.ControlId == "light_mode");
            Assert(lightModeCtrl is not null && lightModeCtrl.SelectOptions.Any(o => o.Value == "ambilight" && o.Label == "流光溢彩"),
                $"Plugin enum option localization missing for light_mode (got '{lightModeCtrl?.SelectOptions.FirstOrDefault()?.Label}').");

            var firedLogs = new List<AutomationExecutionRecord>();
            eng2.Automation.RuleExecuted += rec => firedLogs.Add(rec);

            // Mouse (5%) and Keyboard (8%) MUST NOT trigger EcoFlow's rule or legacy rule!
            await eng2.Automation.OnTelemetryUpdatedAsync(mouseDev, mouseDev.LastTelemetry!);
            await eng2.Automation.OnTelemetryUpdatedAsync(kbDev, kbDev.LastTelemetry!);
            Assert(firedLogs.Count == 0,
                $"Mouse (5%) and Keyboard (8%) must NOT cross-trigger EcoFlow rule (fired={firedLogs.Count}).");

            // EcoFlow drops to 15% -> MUST trigger once with "EcoFlow DELTA 3:battery_percent=15"
            var ecoLowTel = new TelemetrySnapshot
            {
                LogicalDeviceId = ecoDev.LogicalDeviceId,
                Status = DeviceStatus.Online,
                BatteryPercent = 15,
                Charging = false,
                Metrics = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["battery_percent"] = new() { Key = "battery_percent", Value = 15, Unit = "%", UpdatedAtUtc = DateTimeOffset.UtcNow },
                    ["charging"] = new() { Key = "charging", Value = false, UpdatedAtUtc = DateTimeOffset.UtcNow },
                },
            };
            ecoDev.LastTelemetry = ecoLowTel;
            await eng2.Automation.OnTelemetryUpdatedAsync(ecoDev, ecoLowTel);
            Assert(firedLogs.Count == 1 && firedLogs[0].Summary.Contains("EcoFlow DELTA 3:battery_percent=15", StringComparison.Ordinal),
                $"EcoFlow low battery must fire once with DeviceName:MetricKey summary, got count={firedLogs.Count}, summary='{firedLogs.FirstOrDefault()?.Summary}'.");

            // --- Issue #5B: BLE advertisement silence while host is active must NOT drop device offline ---
            var bleBroker = new DeviceBroker(eng2.Database, eng2.Catalog, hidEnumerator: () => []);
            bool hostConnected = true;
            int stopHostCalls = 0;
            bleBroker.IsHostActiveChecker = id => hostConnected && id == "ecoflow.delta3:ble:AA11BB22CC33";
            bleBroker.OnDeviceShouldStopHostAsync = _ => { stopHostCalls++; return Task.CompletedTask; };

            var bleCand = new DiscoveredEndpointCandidate(
                ecoPlugin,
                ecoPlugin.GetDeviceProfile("delta3"),
                new ChannelEndpoint
                {
                    EndpointKey = "ble:AA11BB22CC33",
                    Transport = TransportKind.Ble,
                    BleAddress = "AA:11:BB:22:CC:33",
                    Priority = 40,
                    State = EndpointState.Available,
                },
                "EcoFlow DELTA 3 BLE",
                "ecoflow.delta3:ble:AA11BB22CC33",
                "ble:AA:11:BB:22:CC:33",
                new());

            await bleBroker.ReconcileCandidatesAsync([bleCand]);
            var bleDev = bleBroker.GetDevice("ecoflow.delta3:ble:AA11BB22CC33");
            Assert(bleDev is not null && bleDev.IsOnline && bleDev.ActiveTransport == TransportKind.Ble,
                "Initial BLE discovery must bring EcoFlow DELTA 3 online.");

            // Simulate EcoFlow stopping BLE advertisements once GATT link is active (6 consecutive empty scans > BleMissThreshold=3)
            for (int i = 0; i < 6; i++)
            {
                await bleBroker.ReconcileCandidatesAsync([]);
            }
            Assert(bleDev!.IsOnline && bleDev.Status == DeviceStatus.Online && stopHostCalls == 0,
                $"Connected BLE device must remain Online across silent scans while host is active (online={bleDev.IsOnline}, stopCalls={stopHostCalls}).");

            // Now simulate host reporting disconnect / stopping -> must tolerate 2 grace polls, then drop offline on 3rd miss
            hostConnected = false;
            await bleBroker.ReconcileCandidatesAsync([]);
            await bleBroker.ReconcileCandidatesAsync([]);
            Assert(bleDev.IsOnline && stopHostCalls == 0, "BLE device should stay online within BleMissThreshold grace window.");

            await bleBroker.ReconcileCandidatesAsync([]);
            Assert(!bleDev.IsOnline && bleDev.Status == DeviceStatus.Offline && stopHostCalls == 1,
                $"Disconnected BLE device must go Offline after BleMissThreshold misses (online={bleDev.IsOnline}, stopCalls={stopHostCalls}).");

            bleBroker.Dispose();
        }
        finally
        {
            try { Directory.Delete(tempData, recursive: true); } catch { }
        }
    }

    private static void PumpDispatcher(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static string FindRealPluginsDirectory()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && cur is not null; i++)
        {
            var candidate = Path.Combine(cur.FullName, "plugins");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "ecoflow.delta3", "manifest.json")))
                return candidate;
            cur = cur.Parent;
        }
        return @"D:\Project\allthecontrol\plugins";
    }

    private static string FindRealLocalesDirectory()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && cur is not null; i++)
        {
            var candidate = Path.Combine(cur.FullName, "locales");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "zh_CN.json")))
                return candidate;
            cur = cur.Parent;
        }
        return @"D:\Project\allthecontrol\main\locales";
    }

    private static (string ExePath, string DllPath) FindX86HostRunner()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        string? x86Dll = null;
        for (int i = 0; i < 10 && cur is not null; i++)
        {
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var c = Path.Combine(cur.FullName, "src", "ATC.Host.x86", "bin", cfg, "net8.0-windows", "ATC.Host.x86.dll");
                if (File.Exists(c)) { x86Dll = c; break; }
            }
            if (x86Dll is not null) break;
            cur = cur.Parent;
        }
        x86Dll ??= @"D:\Project\allthecontrol\main\src\ATC.Host.x86\bin\Debug\net8.0-windows\ATC.Host.x86.dll";
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string x86Dotnet = Path.Combine(pf86, "dotnet", "dotnet.exe");
        return (x86Dotnet, x86Dll);
    }

    private static ClientWebSocket CreateLoopbackClient()
    {
        var ws = new ClientWebSocket();
        ws.Options.Proxy = null;
        return ws;
    }

    private static async Task TestWebSocketAuthAsync(AtcEngine engine, int port)
    {
        using (var badWs = CreateLoopbackClient())
        {
            bool rejected = false;
            try { await badWs.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws"), CancellationToken.None); }
            catch (WebSocketException) { rejected = true; }
            Assert(rejected, "Unauthenticated WS handshake must be rejected with 401.");
        }

        using (var ws4401 = CreateLoopbackClient())
        {
            await ws4401.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?token=badtoken&auth_mode=close4401"), CancellationToken.None);
            var buf = new byte[256];
            var res = await ws4401.ReceiveAsync(buf, CancellationToken.None);
            Assert(res.MessageType == WebSocketMessageType.Close && (int?)res.CloseStatus == 4401,
                $"Expected close code 4401, got {res.CloseStatus}");
        }

        var token1 = engine.GatewayOptions.Token;
        using (var okWs = CreateLoopbackClient())
        {
            okWs.Options.SetRequestHeader("Authorization", $"Bearer {token1}");
            await okWs.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws"), CancellationToken.None);
            var msg = await ReceiveTextAsync(okWs);
            Assert(msg.Contains("\"event\":\"snapshot\""), $"Expected initial snapshot, got: {msg}");

            await SendTextAsync(okWs, "ping");
            var pong = await ReceiveTextAsync(okWs);
            Assert(pong.Contains("\"event\":\"pong\""), $"Expected pong, got: {pong}");
        }

        var token2 = engine.ResetGatewayToken();
        Assert(!string.Equals(token1, token2, StringComparison.Ordinal), "ResetWsToken must generate a new token.");

        using (var staleWs = CreateLoopbackClient())
        {
            bool rejected = false;
            try
            {
                staleWs.Options.SetRequestHeader("X-ATC-Token", token1);
                await staleWs.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws"), CancellationToken.None);
            }
            catch (WebSocketException) { rejected = true; }
            Assert(rejected, "Old token must fail after ResetWsToken().");
        }

        using (var newWs = CreateLoopbackClient())
        {
            newWs.Options.SetRequestHeader("X-ATC-Token", token2);
            await newWs.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws"), CancellationToken.None);
            var snap = await ReceiveTextAsync(newWs);
            Assert(snap.Contains("\"event\":\"snapshot\""), "New token via X-ATC-Token must succeed.");
        }
    }

    private static async Task TestCrossProcessIpcAndRefreshAsync(AtcEngine engine, int port)
    {
        var p64 = engine.Catalog.Plugins["sim.x64_kb"];
        var p32 = engine.Catalog.Plugins["sim.x86_mouse"];

        var ep64 = new ChannelEndpoint
        {
            EndpointKey = "hid:0x3434:0x0101:kb1",
            Transport = TransportKind.Wired,
            Vid = "0x3434",
            Pid = "0x0101",
            SerialNumber = "KB-SN-1",
            Priority = TransportKind.Wired.GetPriority(),
            RawInfo = new() { ["serial_number"] = "KB-SN-1", ["simulated_canonical_uid"] = "HW-KB-001" },
        };
        var ep32 = new ChannelEndpoint
        {
            EndpointKey = "hid:0x1D57:0xFA65:m1",
            Transport = TransportKind.Dongle24G,
            Vid = "0x1D57",
            Pid = "0xFA65",
            SerialNumber = "M-SN-1",
            Priority = TransportKind.Dongle24G.GetPriority(),
            RawInfo = new() { ["serial_number"] = "M-SN-1" },
        };

        await engine.Broker.ReconcileCandidatesAsync(
        [
            new DiscoveredEndpointCandidate(p64, p64.GetDeviceProfile(), ep64, "Sim x64 KB", "sim.x64_kb:sn:KB-SN-1", "dongle:kb", new()),
            new DiscoveredEndpointCandidate(p32, p32.GetDeviceProfile(), ep32, "Sim x86 Mouse", "sim.x86_mouse:sn:M-SN-1", "dongle:mouse", new()),
        ]);

        var insts = engine.Scheduler.ListInstances();
        var x64Inst = insts.First(i => i.PluginId == "sim.x64_kb");
        var x86Inst = insts.First(i => i.PluginId == "sim.x86_mouse");
        Assert(x64Inst.State == "running" && x64Inst.Arch == ArchKind.X64, $"Expected x64 persistent running, got {x64Inst.State} ({x64Inst.LastError})");
        Assert(x86Inst.State == "stopped" && x86Inst.Arch == ArchKind.X86, $"Expected x86 on_demand cold, got {x86Inst.State}");

        var refreshRes = await engine.RefreshDeviceAsync("sim.x86_mouse:sn:M-SN-1");
        Assert(refreshRes.Success && refreshRes.Telemetry is not null, $"x86 active refresh failed: {refreshRes.Error}");

        var ctrlRes = await engine.Scheduler.SendControlAsync("sim.x86_mouse:sn:M-SN-1", new ControlCommand
        {
            Capability = "stateful_switch",
            Payload = new() { ["dpi_stage_1"] = 3200 },
        });
        Assert(ctrlRes["bits"]?.ToString() == "32bit", $"Expected 32bit child process, got {ctrlRes["bits"]}");

        var pixels = new byte[18];
        Array.Fill<byte>(pixels, 0x7F);
        var seq = await engine.Scheduler.PushFrameAsync("sim.x86_mouse:sn:M-SN-1", pixels, 3, 2, ColorFormat.Rgb888);
        Assert(seq > 0, "Expected Seqlock sequence > 0");
        await Task.Delay(350);

        var verifyShm = await engine.Scheduler.SendControlAsync("sim.x86_mouse:sn:M-SN-1", new ControlCommand
        {
            Capability = "stateful_switch",
            Payload = new(),
        });
        Assert(long.Parse(verifyShm["last_frame_seq"]!.ToString()!) == seq, "x86 host should have read exact SHM seq.");
        Assert(int.Parse(verifyShm["last_frame_bytes"]!.ToString()!) == 18, "x86 host should have read 18 SHM bytes.");

        var allRef = await engine.RefreshAllDevicesAsync();
        Assert(allRef.Count == 2 && allRef.All(r => r.Success), "Global RefreshAllDevicesAsync must refresh both devices.");

        using var ws = CreateLoopbackClient();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?token={engine.GatewayOptions.Token}"), CancellationToken.None);
        _ = await ReceiveTextAsync(ws);
        await SendTextAsync(ws, "{\"jsonrpc\":\"2.0\",\"id\":\"rpc1\",\"method\":\"device.refresh\",\"params\":{\"logicalDeviceId\":\"sim.x64_kb:sn:KB-SN-1\"}}");
        var rpcReply = await ReceiveUntilIdAsync(ws, "rpc1");
        Assert(rpcReply.Contains("\"success\":true"), $"WS device.refresh RPC failed: {rpcReply}");
    }

    private static async Task TestMultiModeLifecycleAndDisconnectDeleteAsync(AtcEngine engine)
    {
        var p64 = engine.Catalog.Plugins["sim.x64_kb"];
        var dongleEp = new ChannelEndpoint
        {
            EndpointKey = "hid:0x3434:0x0102:kb_24g",
            Transport = TransportKind.Dongle24G,
            Vid = "0x3434",
            Pid = "0x0102",
            Priority = TransportKind.Dongle24G.GetPriority(),
        };
        var wiredEp = engine.Broker.GetDevice("sim.x64_kb:sn:KB-SN-1")!.Endpoints[0];

        await engine.Broker.ReconcileCandidatesAsync(
        [
            new DiscoveredEndpointCandidate(p64, p64.GetDeviceProfile(), wiredEp, "Sim x64 KB", "sim.x64_kb:sn:KB-SN-1", "dongle:kb", new()),
            new DiscoveredEndpointCandidate(p64, p64.GetDeviceProfile(), dongleEp, "Sim x64 KB 2.4G", "sim.x64_kb:hw:temp_dongle", "dongle:kb", new()),
        ]);

        var merged = await engine.Broker.MergeCanonicalUidAsync("sim.x64_kb:hw:temp_dongle", "HW-KB-001");
        Assert(merged is not null && merged.LogicalDeviceId == "sim.x64_kb:sn:KB-SN-1", "Merged device should target original canonical LogicalDevice.");
        Assert(merged!.Endpoints.Count == 2, $"Expected 2 endpoints after merge, got {merged.Endpoints.Count}");
        Assert(engine.Broker.GetDevice("sim.x64_kb:hw:temp_dongle") is null, "Duplicate temporary device ID should be removed.");

        var switched = await engine.Broker.SetPreferredTransportAsync("sim.x64_kb:sn:KB-SN-1", TransportPreference.Dongle24G);
        Assert(switched?.ActiveTransport == TransportKind.Dongle24G, "PreferredTransport switch should select Dongle24G.");

        var disc = await engine.Broker.DisconnectDeviceAsync("sim.x64_kb:sn:KB-SN-1");
        Assert(disc?.Status == DeviceStatus.Disconnected && disc.IsManuallyDisconnected, "Disconnect must mark Disconnected.");
        Assert(!engine.Scheduler.IsDeviceActive("sim.x64_kb:sn:KB-SN-1"), "Host should stop on manual disconnect.");

        var p32 = engine.Catalog.Plugins["sim.x86_mouse"];
        var mouseEp = engine.Broker.GetDevice("sim.x86_mouse:sn:M-SN-1")!.Endpoints[0];
        bool deleted = await engine.Broker.DeleteDeviceAsync("sim.x86_mouse:sn:M-SN-1", ignoreEndpoint: true);
        Assert(deleted && engine.Broker.GetDevice("sim.x86_mouse:sn:M-SN-1") is null, "Deleted device must be removed.");

        await engine.Broker.ReconcileCandidatesAsync(
        [
            new DiscoveredEndpointCandidate(p32, p32.GetDeviceProfile(), mouseEp, "Sim x86 Mouse", "sim.x86_mouse:sn:M-SN-1", "dongle:mouse", new()),
        ]);
        Assert(engine.Broker.GetDevice("sim.x86_mouse:sn:M-SN-1") is null, "Ignored endpoint must NOT respawn after deletion.");
    }

    private static async Task TestAutomationEngineAsync(AtcEngine engine)
    {
        var notifyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var countdownTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        engine.AutomationNotificationRaised += _ => notifyTcs.TrySetResult(true);
        engine.PowerCountdownChanged += evt =>
        {
            if (!evt.Cancelled && !evt.Executed && evt.RemainingSeconds > 0)
                countdownTcs.TrySetResult(evt.RequestId);
            if (evt.Cancelled)
                cancelledTcs.TrySetResult(true);
        };

        var rule = new AutomationRule
        {
            Id = "test_power_rule",
            Name = "Test Battery Shutdown",
            Enabled = true,
            Trigger = new AutomationTrigger
            {
                Kind = TriggerKind.TelemetryThreshold,
                DeviceId = "test:ups:1",
                DeviceName = "Test UPS",
                MetricKey = "battery_percent",
                MetricBinding = "Test UPS:battery_percent",
                Operator = ComparisonOp.Lte,
                Threshold = 20,
            },
            Conditions = [new AutomationCondition { Field = "charging", Operator = ComparisonOp.Eq, ExpectedValue = "false" }],
            Hysteresis = 5,
            SustainedSeconds = 2,
            CooldownSeconds = 60,
            Actions =
            [
                new AutomationAction { Kind = ActionKind.Notify, NotificationTitle = "Low", NotificationMessage = "Low", PlaySound = false },
                new AutomationAction { Kind = ActionKind.SystemPower, PowerAction = PowerActionKind.Shutdown, CountdownSeconds = 10 },
            ],
        };
        engine.Automation.SaveRule(rule);

        var dev = new LogicalDevice { LogicalDeviceId = "test:ups:1", DisplayName = "Test UPS", IsOnline = true, Status = DeviceStatus.Online };
        var lowTel = new TelemetrySnapshot
        {
            LogicalDeviceId = dev.LogicalDeviceId,
            Status = DeviceStatus.Online,
            BatteryPercent = 18,
            Charging = false,
            Metrics = new()
            {
                ["battery_percent"] = new() { Key = "battery_percent", Value = 18 },
                ["charging"] = new() { Key = "charging", Value = false },
            },
        };
        dev.LastTelemetry = lowTel;

        await engine.Automation.OnTelemetryUpdatedAsync(dev, lowTel);
        Assert(!notifyTcs.Task.IsCompleted, "Rule must not fire before SustainedSeconds elapsed.");

        await Task.Delay(2300);
        await engine.Automation.OnTelemetryUpdatedAsync(dev, lowTel);

        await notifyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reqId = await countdownTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert(engine.CancelPowerCountdown(reqId), "CancelPowerCountdown should abort active countdown.");
        await cancelledTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task SendTextAsync(ClientWebSocket ws, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
    }

    private static async Task<string> ReceiveTextAsync(ClientWebSocket ws)
    {
        var buf = new byte[32768];
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(buf, CancellationToken.None);
            ms.Write(buf, 0, res.Count);
            if (res.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task<string> ReceiveUntilIdAsync(ClientWebSocket ws, string id)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(8);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var msg = await ReceiveTextAsync(ws);
            if (msg.Contains($"\"{id}\"")) return msg;
        }
        throw new TimeoutException($"Timed out waiting for WS RPC reply id={id}");
    }

    private static void WriteMockPlugins(string pluginsDir)
    {
        var p64 = Path.Combine(pluginsDir, "sim.x64_kb");
        Directory.CreateDirectory(Path.Combine(p64, "devices"));
        File.WriteAllText(Path.Combine(p64, "manifest.json"), """
        {
          "schema_version": "2.0",
          "id": "sim.x64_kb",
          "name": "Simulated x64 Keyboard",
          "version": "2.0.0",
          "runtime": "dotnet",
          "arch": "x64",
          "run_mode": "persistent",
          "shm": { "enabled": true, "buffer_bytes": 16384, "fps_limit": 60 },
          "resource_lock_key": "dongle:kb",
          "devices_dir": "devices",
          "default_device_profile": "kb_default"
        }
        """);
        File.WriteAllText(Path.Combine(p64, "devices", "kb_default.json"), """
        {
          "schema_version": "2.0",
          "id": "kb_default",
          "name": "Simulated x64 Keyboard",
          "match": { "usb_hid": [{ "vid": "0x3434", "pid": "0x0101", "transport_hint": "wired" }] },
          "capabilities": [{ "type": "telemetry", "name": "kb_tel", "schema": { "metrics": ["battery_percent"] } }]
        }
        """);

        var p32 = Path.Combine(pluginsDir, "sim.x86_mouse");
        Directory.CreateDirectory(Path.Combine(p32, "devices"));
        File.WriteAllText(Path.Combine(p32, "manifest.json"), """
        {
          "schema_version": "2.0",
          "id": "sim.x86_mouse",
          "name": "Simulated x86 Mouse",
          "version": "2.0.0",
          "runtime": "dotnet",
          "arch": "x86",
          "run_mode": "on_demand",
          "idle_timeout_sec": 15,
          "shm": { "enabled": true, "buffer_bytes": 4096, "fps_limit": 30 },
          "resource_lock_key": "dongle:mouse",
          "devices_dir": "devices",
          "default_device_profile": "mouse_default"
        }
        """);
        File.WriteAllText(Path.Combine(p32, "devices", "mouse_default.json"), """
        {
          "schema_version": "2.0",
          "id": "mouse_default",
          "name": "Simulated x86 Mouse",
          "match": { "usb_hid": [{ "vid": "0x1D57", "pid": "0xFA65", "transport_hint": "dongle_24g" }] },
          "capabilities": [{ "type": "stateful_switch", "name": "ctrl", "schema": { "switches": { "dpi_stage_1": { "label": "DPI 1", "value_type": "int", "value": 800, "min_value": 50, "max_value": 26000 } } } }]
        }
        """);
    }
}
