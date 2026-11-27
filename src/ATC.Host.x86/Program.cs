using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ATC.Host.Common;
using ATC.Host.Common.Adapters;
using ATC.Host.x86.Plugins.Inphic;
using ATC.Sdk.Adapters;

[assembly: SupportedOSPlatform("windows")]

if (args.Length >= 1 && args[0].Equals("--self-test", StringComparison.OrdinalIgnoreCase))
{
    return RunX86SelfTest(args.Skip(1).ToArray());
}

var factory = AtcPluginRegistry.CreateFactory(typeof(InphicMouseAdapter).Assembly, _ => new SimulatedDemoAdapter());
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var runner = new HostWorkerRunner(factory);
return await runner.RunAsync(args, cts.Token);

static int RunX86SelfTest(string[] extraArgs)
{
    if (IntPtr.Size != 4)
    {
        Console.Error.WriteLine($"Expected 32-bit x86 process, got pointer size {IntPtr.Size}.");
        return 11;
    }

    int nativeStructSize = Marshal.SizeOf<HidDeviceInfoNative>();
    if (nativeStructSize != 36)
    {
        Console.Error.WriteLine($"HidDeviceInfoNative size mismatch: {nativeStructSize} != 36.");
        return 12;
    }

    var begin = InphicProtocol.BuildSessionBeginPacket();
    var dpi = InphicProtocol.BuildDpiPerfPacket([800, 1600, 3200, 6400, 12800, 26000, 500, 500], 2, 6);
    var light = InphicProtocol.BuildLightingPowerPacket(3, 8, 6, (0, 255, 0), 1.0, 10, 8);
    var rate = InphicProtocol.BuildPollingRatePacket(4000);
    var wake = InphicProtocol.BuildWakeModePacket(1);
    var keymap = InphicProtocol.BuildKeymapPacket(InphicProtocol.DefaultKeymapSlots);
    var fa65 = InphicProtocol.WrapFa65Frame(light);

    if (begin.Length != 10 || dpi.Length != 56 || light.Length != 15 || rate.Length != 9 || wake.Length != 8 || keymap.Length != 59 || fa65.Length != 65)
    {
        Console.Error.WriteLine("INPHIC packet length check failed.");
        return 13;
    }

    foreach (byte mb in InphicProtocol.DefaultModelBytes)
    {
        var osdBatt = InphicProtocol.ParseOsdReport([0x04, mb, 0x40, 0x01, 77]);
        var osdDpi = InphicProtocol.ParseOsdReport([0x04, mb, 0x10, 0x03, 0x00]);
        if (osdBatt is null || osdBatt.BatteryPercent != 77 || osdBatt.Charging != false ||
            osdDpi is null || osdDpi.ActiveDpiStage != 3)
        {
            Console.Error.WriteLine($"OSD parser check failed for model byte 0x{mb:X2}.");
            return 14;
        }
    }

    string? pluginDir = extraArgs.FirstOrDefault(d => Directory.Exists(d));
    if (!string.IsNullOrWhiteSpace(pluginDir))
    {
        InphicNativeInterop.ConfigureSearchDirectories([
            Path.Combine(pluginDir, "native", "x86"),
            Path.Combine(pluginDir, "native"),
        ]);
        if (!InphicNativeInterop.VerifyNativeLibrariesLoadable())
        {
            Console.Error.WriteLine($"Failed to load 32-bit native DLLs from '{pluginDir}'.");
            return 15;
        }
    }

    Console.WriteLine($"X86_SELFTEST_OK: PtrSize={IntPtr.Size}, StructBytes={nativeStructSize}, ModelsTested={InphicProtocol.DefaultModelBytes.Count}");
    return 0;
}
