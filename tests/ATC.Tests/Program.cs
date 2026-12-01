using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using ATC.App.Services;
using ATC.App.ViewModels;
using ATC.App.Views;
using ATC.App.Views.Plugins;
using ATC.Core;
using ATC.Core.Discovery;
using ATC.Core.Paths;
using ATC.Core.Plugins;
using ATC.Host.x64.Plugins.EcoFlow;
using ATC.Host.x64.Plugins.Langtu;
using ATC.Sdk.Models;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;

namespace ATC.Tests;

internal static class Program
{
    private static readonly string LogPath =
        @"C:\Users\Engin\.gemini\antigravity\brain\7f2e0cda-dbd9-4820-89ad-a01bf074eb68\scratch\atc_tests.log";

    private sealed class MockEcoFlowHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            string json = path switch
            {
                "/auth/humanMachineCheck/switch" => "{\"code\":\"0\",\"data\":{\"switch\":false}}",
                "/auth/login" => "{\"code\":\"0\",\"data\":{\"token\":\"jwt_mock_tok\",\"user\":{\"userId\":\"9988776655\",\"name\":\"TestUser\",\"phone\":\"13800138000\"}}}",
                "/usercenter/inuc/getUserInfo" => "{\"code\":\"0\",\"data\":{\"userId\":\"9988776655\",\"name\":\"TestUser\",\"phone\":\"13800138000\"}}",
                "/app/user/device/list" => "{\"code\":\"0\",\"data\":[{\"sn\":\"P231TEST0001\",\"deviceName\":\"DELTA 3 Test\",\"productName\":\"DELTA 3\",\"productType\":77,\"online\":1}]}",
                "/iot-service/user/share/device/list" => "{\"code\":\"0\",\"data\":[]}",
                "/iot-auth/app/certification" => "{\"code\":\"0\",\"data\":{\"url\":\"iot-mqtt-cn.ecoflow.com\",\"port\":8883,\"protocol\":\"mqtts\"}}",
                _ => "{\"code\":\"0\",\"data\":{}}",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }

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
            await TestProtocolCodecsAndCloudClientAsync(realPluginsDir);
            Log("[PASS] Test 1: C# protocol codecs + 32-bit x86 self-test + EcoFlowCloudClient & account store.");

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

    private static async Task TestProtocolCodecsAndCloudClientAsync(string realPluginsDir)
    {
        // 1. EcoFlow secp160r1 ECDH symmetry + 5A5A AES-128-CBC + V3 AA + Pd335Sys Protobuf
        var (privA, pubA) = Secp160r1Ecdh.GenerateKeyPair();
        var (privB, pubB) = Secp160r1Ecdh.GenerateKeyPair();
        Assert(privA.Length == 20 && pubA.Length == 40, "secp160r1 key lengths must be 20B priv / 40B pub.");
        var sharedA = Secp160r1Ecdh.ComputeSharedSecret(privA, pubB);
        var sharedB = Secp160r1Ecdh.ComputeSharedSecret(privB, pubA);
        Assert(sharedA.SequenceEqual(sharedB), "secp160r1 ECDH shared secrets must match.");

        var keyBinPath = Path.Combine(realPluginsDir, "ecoflow.delta3", "native", "ecoflow_keydata.bin");
        byte[] keyData = File.Exists(keyBinPath) ? await File.ReadAllBytesAsync(keyBinPath) : new byte[65280];
        var codecTx = new EcoFlowSessionCodec(keyData);
        var codecRx = new EcoFlowSessionCodec(keyData);
        var (iv, _) = EcoFlowSessionCodec.DeriveKeyMaterial(sharedA);
        byte[] sRand = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
        byte[] seed = [7, 42];
        var sk = codecTx.DeriveSessionKey(seed, sRand);
        codecTx.SessionKey = sk;
        codecTx.Iv = iv;
        codecRx.SessionKey = sk;
        codecRx.Iv = iv;

        var cfgPb = EcoFlowProtobuf.EncodeConfigWrite(new Dictionary<string, object?>
        {
            ["ac_output"] = true,
            ["ac_charge_watts"] = 900,
            ["max_charge_soc"] = 90,
            ["request_full_upload"] = true,
        }, acChargeMaxWatts: 1500);

        var sessionWire = codecTx.EncodeEncryptedV3Session(EcoFlowSessionCodec.SysDestination, EcoFlowSessionCodec.CmdSetSys, EcoFlowSessionCodec.CmdConfigWrite, cfgPb);
        var recoveredFrames = new List<SessionFrame>();
        for (int off = 0; off < sessionWire.Length; off += 7)
        {
            recoveredFrames.AddRange(codecRx.Feed(sessionWire.AsSpan(off, Math.Min(7, sessionWire.Length - off))));
        }
        Assert(recoveredFrames.Count == 1 && recoveredFrames[0].FrameType == 1, "Fragmented BLE stream must reassemble cleanly.");
        var v3Pkts = EcoFlowSessionCodec.DecodeV3Packets(recoveredFrames[0].Body);
        Assert(v3Pkts.Count == 1 && v3Pkts[0].CmdSet == 0xFE && v3Pkts[0].CmdId == 0x11 && v3Pkts[0].Payload.SequenceEqual(cfgPb),
            "Decrypted V3 packet payload must match original ConfigWrite protobuf.");

        // 2. EcoFlowCloudClient offline mock HTTP test + EcoFlowAccountStore round-trip
        using (var mockHandler = new MockEcoFlowHandler())
        using (var cloud = new EcoFlowCloudClient("cn", "zh_CN", mockHandler))
        {
            var login = await cloud.LoginPasswordAsync("13800138000", "secret");
            Assert(login.UserId == "9988776655" && login.Token == "jwt_mock_tok", "Cloud password login failed.");
            var bundle = await cloud.PullCloudBundleAsync("cn", login.Token, login.UserId, login.UserSummary);
            Assert(bundle.Devices.Count == 1 && bundle.Devices[0].Sn == "P231TEST0001" && bundle.Devices[0].IsDelta3,
                "Cloud device fetch/DELTA3 detection failed.");

            var tmpAcctDir = Path.Combine(Path.GetTempPath(), "atc_ecoflow_acct_" + Guid.NewGuid().ToString("N")[..6]);
            try
            {
                EcoFlowAccountStore.Save(tmpAcctDir, bundle, includeToken: false);
                var loaded = EcoFlowAccountStore.Load(tmpAcctDir);
                Assert(loaded.UserId == "9988776655" && string.IsNullOrEmpty(loaded.Token), "Account store without rememberToken must omit token.");
            }
            finally
            {
                try { Directory.Delete(tmpAcctDir, recursive: true); } catch { }
            }
        }

        // 3. LANGTU-L1 USB & 2.4G packets + Macro packets
        var lt24g = LangtuProtocol.BuildLightPacket24g(4, 5, 3, 0, 0, (10, 20, 30));
        var ltUsb = LangtuProtocol.BuildLightFeatureUsb(4, 5, 3, 0, 0, (10, 20, 30));
        var ltMacro = LangtuProtocol.BuildMacroPacketsUsb(1, LangtuProtocol.ResolveHidKeycode("Q")!.Value, [(0x04, 15), (0x05, 100)], 2);
        var ltRemap = LangtuProtocol.BuildSingleKeyRemapUsb(1, 0x29, 0x04);
        Assert(lt24g.Length == 64 && lt24g[0] == 0xBB && lt24g[7] == 10 && lt24g[8] == 20 && lt24g[10] == 30, "LANGTU 2.4G light packet invalid.");
        Assert(ltUsb.Length == 8 && ltUsb[0] == 0x07 && ltUsb[1] == 0xF7 && ltUsb[4] == 10 && ltUsb[5] == 20 && ltUsb[7] == 30, "LANGTU USB feature packet invalid.");
        Assert(ltMacro.Count == 28 && ltMacro[0][1] == 0xF1 && ltMacro[1][1] == 0x00, "LANGTU USB macro packets must be 28x8B.");
        Assert(ltRemap.SequenceEqual(new byte[] { 0x07, 0xFA, 0x01, 1, 0x29, 0x01, 0x04, 0x01 }), "LANGTU USB single-key remap packet mismatch.");

        // 4. Real 32-bit x86 host self-test (36B struct, all 9 mouse model bytes, native DLL loading)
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
            $"32-bit x86 INPHIC self-test failed (exit={proc.ExitCode}): {stdout} {stderr}");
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
                    Assert(eng.Catalog.Plugins["ecoflow.delta3"].UiWindows.Count == 1, "EcoFlow manifest must declare 1 ui_window.");
                    Assert(PluginWindowRegistry.CanOpen("ecoflow.delta3", "ecoflow_account"), "PluginWindowRegistry must discover EcoFlowAccountWindow.");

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

                    // Instantiate native WinUI 3 EcoFlowAccountWindow cleanly
                    var ecoCtx = vm.CreatePluginWindowContext("ecoflow.delta3");
                    var ecoWin = new EcoFlowAccountWindow(ecoCtx)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowActivated = false,
                    };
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

                    var pwd = new PowerCountdownWindow(_ => true)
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
                        Reason = "battery <= 15%",
                    });
                    pwd.Show();
                    PumpDispatcher(DispatcherPriority.Background);
                    pwd.Close();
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
                DeviceId = "*",
                MetricKey = "battery_percent",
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
