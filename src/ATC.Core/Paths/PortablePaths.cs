namespace ATC.Core.Paths;

/// <summary>
/// Resolves all portable runtime directories relative to the executable base folder,
/// with automatic fallback to source tree locations during local development/testing.
/// </summary>
public sealed class PortablePaths
{
    public string BaseDirectory { get; }
    public string DataDirectory { get; }
    public string LogsDirectory { get; }
    public string PluginsDirectory { get; }
    public string LocalesDirectory { get; }
    public string ThemesDirectory { get; }
    public string HostsDirectory { get; }
    public string DatabasePath { get; }

    public PortablePaths(
        string? baseDirectory = null,
        string? dataDirectory = null,
        string? pluginsDirectory = null,
        string? localesDirectory = null,
        string? themesDirectory = null,
        string? hostsDirectory = null)
    {
        BaseDirectory = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
        DataDirectory = Path.GetFullPath(dataDirectory ?? Path.Combine(BaseDirectory, "data"));
        LogsDirectory = Path.Combine(DataDirectory, "logs");
        DatabasePath = Path.Combine(DataDirectory, "atc.db");

        PluginsDirectory = ResolveExistingOrFallback(
            pluginsDirectory ?? Path.Combine(BaseDirectory, "plugins"),
            "plugins");

        LocalesDirectory = ResolveExistingOrFallback(
            localesDirectory ?? Path.Combine(BaseDirectory, "locales"),
            "locales");

        ThemesDirectory = Path.GetFullPath(themesDirectory ?? Path.Combine(BaseDirectory, "themes"));
        HostsDirectory = Path.GetFullPath(hostsDirectory ?? Path.Combine(BaseDirectory, "hosts"));
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(PluginsDirectory);
        Directory.CreateDirectory(LocalesDirectory);
        Directory.CreateDirectory(HostsDirectory);
    }

    public string ResolveHostExecutable(bool isX86)
    {
        var exeName = isX86 ? "ATC.Host.x86.exe" : "ATC.Host.x64.exe";
        var archFolder = isX86 ? "x86" : "x64";

        var portable = Path.Combine(HostsDirectory, archFolder, exeName);
        if (File.Exists(portable))
        {
            return portable;
        }

        var sibling = Path.Combine(BaseDirectory, exeName);
        if (File.Exists(sibling))
        {
            return sibling;
        }

        // Dev build-output fallback matching configuration first (Debug <-> Release)
        var repoDotnet = FindParentDirectory(BaseDirectory, "ATC.sln");
        if (repoDotnet is not null)
        {
            var projFolder = isX86 ? "ATC.Host.x86" : "ATC.Host.x64";
            string[] configs = BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                ? ["Release", "Debug"]
                : ["Debug", "Release"];
            foreach (var cfg in configs)
            {
                var binRoot = Path.Combine(repoDotnet, "src", projFolder, "bin", cfg);
                if (!Directory.Exists(binRoot))
                {
                    continue;
                }
                var hit = Directory.GetFiles(binRoot, exeName, SearchOption.AllDirectories).FirstOrDefault();
                if (hit is not null)
                {
                    return hit;
                }
            }
        }

        return portable;
    }

    private string ResolveExistingOrFallback(string preferredPath, string relativeMarker)
    {
        var fullPreferred = Path.GetFullPath(preferredPath);
        if (IsValidMarkerDirectory(fullPreferred, relativeMarker))
        {
            return fullPreferred;
        }

        var cursor = new DirectoryInfo(BaseDirectory);
        while (cursor is not null)
        {
            var candidate = Path.Combine(cursor.FullName, relativeMarker);
            if (IsValidMarkerDirectory(candidate, relativeMarker))
            {
                return Path.GetFullPath(candidate);
            }
            cursor = cursor.Parent;
        }

        return fullPreferred;
    }

    private static bool IsValidMarkerDirectory(string dir, string relativeMarker)
    {
        if (!Directory.Exists(dir))
        {
            return false;
        }

        if (string.Equals(relativeMarker, "plugins", StringComparison.OrdinalIgnoreCase))
        {
            return Directory.EnumerateDirectories(dir)
                .Any(sub => File.Exists(Path.Combine(sub, "manifest.json")));
        }

        return Directory.EnumerateFileSystemEntries(dir).Any();
    }

    private static string? FindParentDirectory(string startPath, string sentinelFile)
    {
        var cursor = new DirectoryInfo(startPath);
        while (cursor is not null)
        {
            if (File.Exists(Path.Combine(cursor.FullName, sentinelFile)))
            {
                return cursor.FullName;
            }
            cursor = cursor.Parent;
        }
        return null;
    }
}
