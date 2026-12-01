using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using ATC.Sdk.Models;

namespace ATC.Sdk.Adapters;

/// <summary>
/// Isolated AssemblyLoadContext for external .NET plugin driver and UI assemblies.
/// Shares host SDK, WinRT, and WPF-UI contracts with AssemblyLoadContext.Default while resolving
/// plugin-private managed and native (native/x64 or native/x86) dependencies from the plugin directory.
/// </summary>
public sealed class PluginAssemblyLoadContext : AssemblyLoadContext
{
    private static readonly HashSet<string> SharedHostAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "ATC.Sdk",
        "Wpf.Ui",
        "Wpf.Ui.Abstractions",
        "Microsoft.Windows.SDK.NET",
        "WinRT.Runtime",
        "PresentationCore",
        "PresentationFramework",
        "WindowsBase",
        "ReachFramework",
        "DirectWriteForwarder",
        "System.Xaml",
    };

    private static readonly string[] SharedHostPrefixes =
    [
        "System.",
        "Microsoft.Win32.",
        "UIAutomation",
        "PresentationFramework.",
    ];

    private readonly string _pluginDir;
    private readonly string _assemblyDir;
    private readonly AssemblyDependencyResolver _resolver;

    public PluginAssemblyLoadContext(string pluginDir, string entryAssemblyPath)
        : base(name: $"ATC.Plugin:{Path.GetFileNameWithoutExtension(entryAssemblyPath)}", isCollectible: false)
    {
        _pluginDir = Path.GetFullPath(pluginDir);
        var fullEntry = Path.GetFullPath(entryAssemblyPath);
        _assemblyDir = Path.GetDirectoryName(fullEntry) ?? _pluginDir;
        _resolver = new AssemblyDependencyResolver(fullEntry);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (string.IsNullOrWhiteSpace(name) || IsSharedHostAssembly(name))
        {
            return null;
        }

        var resolved = _resolver.ResolveAssemblyToPath(assemblyName);
        if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
        {
            return LoadFromAssemblyPath(resolved);
        }

        foreach (var candidate in new[]
        {
            Path.Combine(_assemblyDir, name + ".dll"),
            Path.Combine(_pluginDir, "bin", name + ".dll"),
            Path.Combine(_pluginDir, name + ".dll"),
        })
        {
            if (File.Exists(candidate))
            {
                return LoadFromAssemblyPath(candidate);
            }
        }

        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var archSub = Environment.Is64BitProcess ? "x64" : "x86";
        var fileName = unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? unmanagedDllName
            : unmanagedDllName + ".dll";

        foreach (var candidate in new[]
        {
            Path.Combine(_pluginDir, "native", archSub, fileName),
            Path.Combine(_pluginDir, "native", fileName),
            Path.Combine(_assemblyDir, fileName),
        })
        {
            if (File.Exists(candidate))
            {
                return LoadUnmanagedDllFromPath(candidate);
            }
        }

        var resolved = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
        {
            return LoadUnmanagedDllFromPath(resolved);
        }

        return IntPtr.Zero;
    }

    private static bool IsSharedHostAssembly(string name)
    {
        if (SharedHostAssemblies.Contains(name))
        {
            return true;
        }
        foreach (var prefix in SharedHostPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// Dynamically loads external plugin assemblies from plugin directories via <see cref="PluginAssemblyLoadContext"/>.
/// </summary>
public static class PluginAssemblyLoader
{
    private static readonly ConcurrentDictionary<string, Assembly> LoadedAssemblies = new(StringComparer.OrdinalIgnoreCase);

    public static string? ResolveEntryAssemblyPath(string pluginDir, string? explicitRelativePath = null)
    {
        if (string.IsNullOrWhiteSpace(pluginDir) || !Directory.Exists(pluginDir))
        {
            return null;
        }

        var fullPluginDir = Path.GetFullPath(pluginDir);

        if (!string.IsNullOrWhiteSpace(explicitRelativePath))
        {
            var p = ResolveRelativePath(fullPluginDir, explicitRelativePath);
            if (File.Exists(p)) return p;
        }

        var manifestPath = Path.Combine(fullPluginDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                var json = File.ReadAllText(manifestPath);
                var manifest = JsonSerializer.Deserialize<PluginManifest>(json);
                if (!string.IsNullOrWhiteSpace(manifest?.EntryAssembly))
                {
                    var p = ResolveRelativePath(fullPluginDir, manifest.EntryAssembly);
                    if (File.Exists(p)) return p;
                }
            }
            catch
            {
                // Fall back to directory convention scan.
            }
        }

        var binDir = Path.Combine(fullPluginDir, "bin");
        if (Directory.Exists(binDir))
        {
            var dll = Directory.EnumerateFiles(binDir, "*.dll", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f =>
                {
                    var n = Path.GetFileName(f);
                    return !n.Equals("ATC.Sdk.dll", StringComparison.OrdinalIgnoreCase) &&
                           !n.EndsWith(".UI.dll", StringComparison.OrdinalIgnoreCase);
                });
            if (dll is not null) return dll;
        }

        return null;
    }

    public static Assembly LoadPluginAssembly(string pluginDir, string relativeOrFullAssemblyPath)
    {
        var fullPluginDir = Path.GetFullPath(pluginDir);
        var fullAssemblyPath = ResolveRelativePath(fullPluginDir, relativeOrFullAssemblyPath);
        if (!File.Exists(fullAssemblyPath))
        {
            throw new FileNotFoundException($"Plugin assembly not found: '{fullAssemblyPath}'.", fullAssemblyPath);
        }

        return LoadedAssemblies.GetOrAdd(fullAssemblyPath, path =>
        {
            var alc = new PluginAssemblyLoadContext(fullPluginDir, path);
            return alc.LoadFromAssemblyPath(path);
        });
    }

    public static bool TryCreateExternalAdapter(
        string pluginDir,
        string pluginId,
        out IDeviceAdapter? adapter,
        string? explicitEntryAssembly = null)
    {
        adapter = null;
        var entryPath = ResolveEntryAssemblyPath(pluginDir, explicitEntryAssembly);
        if (string.IsNullOrWhiteSpace(entryPath))
        {
            return false;
        }

        var asm = LoadPluginAssembly(pluginDir, entryPath);
        var discovered = AtcPluginRegistry.Discover(asm);
        var key = (pluginId ?? string.Empty).Trim();

        if (discovered.TryGetValue(key, out var desc))
        {
            adapter = desc.Factory();
            return true;
        }

        if (discovered.Count == 1)
        {
            adapter = discovered.Values.First().Factory();
            return true;
        }

        return false;
    }

    private static string ResolveRelativePath(string baseDir, string relativeOrFull)
    {
        var normalized = relativeOrFull.Replace('/', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(normalized)
            ? Path.GetFullPath(normalized)
            : Path.GetFullPath(Path.Combine(baseDir, normalized));
    }
}
