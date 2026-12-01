using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using ATC.Host.Common;
using ATC.Host.Common.Adapters;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;

[assembly: SupportedOSPlatform("windows")]

if (args.Length >= 1 && args[0].Equals("--self-test", StringComparison.OrdinalIgnoreCase))
{
    return RunX86SelfTest(args.Skip(1).ToArray());
}

var factory = AtcPluginRegistry.CreateDynamicFactory(typeof(Program).Assembly, _ => new SimulatedDemoAdapter());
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

    string? pluginDir = extraArgs.FirstOrDefault(d => Directory.Exists(d));
    string loadedPluginId = "none";
    string loadedAdapterName = "none";
    int nativeLoadedCount = 0;

    if (!string.IsNullOrWhiteSpace(pluginDir))
    {
        var manifestPath = Path.Combine(pluginDir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            Console.Error.WriteLine($"Plugin manifest not found at '{manifestPath}'.");
            return 12;
        }

        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath));
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
        {
            Console.Error.WriteLine($"Invalid plugin manifest at '{manifestPath}'.");
            return 13;
        }

        loadedPluginId = manifest.Id;

        if (!PluginAssemblyLoader.TryCreateExternalAdapter(pluginDir, manifest.Id, out var adapter, manifest.EntryAssembly) ||
            adapter is null)
        {
            Console.Error.WriteLine($"Failed to dynamically load x86 plugin assembly for '{manifest.Id}' from '{pluginDir}'.");
            return 14;
        }

        loadedAdapterName = adapter.GetType().FullName ?? adapter.GetType().Name;
        adapter.DisposeAsync().AsTask().GetAwaiter().GetResult();

        var searchDirs = new[]
        {
            Path.Combine(pluginDir, "native", "x86"),
            Path.Combine(pluginDir, "native"),
        }.Where(Directory.Exists).ToList();

        foreach (var dll in manifest.Dependencies.NativeDlls)
        {
            var foundPath = searchDirs
                .Select(dir => Path.Combine(dir, dll))
                .FirstOrDefault(File.Exists);

            if (string.IsNullOrWhiteSpace(foundPath) || !NativeLibrary.TryLoad(foundPath, out _))
            {
                Console.Error.WriteLine($"Failed to load declared 32-bit native DLL '{dll}' from '{pluginDir}'.");
                return 15;
            }
            nativeLoadedCount++;
        }
    }

    Console.WriteLine($"X86_SELFTEST_OK: PtrSize={IntPtr.Size}, Plugin={loadedPluginId}, Adapter={loadedAdapterName}, NativeDllsLoaded={nativeLoadedCount}");
    return 0;
}

internal partial class Program { }
