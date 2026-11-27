using System.Linq.Expressions;
using System.Reflection;
using ATC.Sdk.Models;

namespace ATC.Sdk.Adapters;

/// <summary>
/// Declares a native .NET hardware plugin adapter class for automatic assembly discovery.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AtcPluginAttribute(string pluginId, ArchKind architecture, string displayName) : Attribute
{
    public string PluginId { get; } = pluginId;
    public ArchKind Architecture { get; } = architecture;
    public string DisplayName { get; } = displayName;
}

public sealed record RegisteredPluginDescriptor(
    string PluginId,
    ArchKind Architecture,
    string DisplayName,
    Type AdapterType,
    Func<IDeviceAdapter> Factory);

/// <summary>
/// Discovers <see cref="AtcPluginAttribute"/> implementations in host assemblies without hardcoded switches.
/// </summary>
public static class AtcPluginRegistry
{
    public static IReadOnlyDictionary<string, RegisteredPluginDescriptor> Discover(Assembly assembly)
    {
        var map = new Dictionary<string, RegisteredPluginDescriptor>(StringComparer.OrdinalIgnoreCase);

        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsInterface)
            {
                continue;
            }
            var attr = type.GetCustomAttribute<AtcPluginAttribute>();
            if (attr is null || !typeof(IDeviceAdapter).IsAssignableFrom(type))
            {
                continue;
            }
            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                continue;
            }

            var newExpr = Expression.New(type);
            var castExpr = Expression.Convert(newExpr, typeof(IDeviceAdapter));
            var factory = Expression.Lambda<Func<IDeviceAdapter>>(castExpr).Compile();

            map[attr.PluginId] = new RegisteredPluginDescriptor(
                attr.PluginId,
                attr.Architecture,
                attr.DisplayName,
                type,
                factory);
        }

        return map;
    }

    public static Func<string, IDeviceAdapter> CreateFactory(
        Assembly assembly,
        Func<string, IDeviceAdapter>? fallbackFactory = null)
    {
        var registry = Discover(assembly);
        return pluginId =>
        {
            var key = (pluginId ?? string.Empty).Trim();
            if (registry.TryGetValue(key, out var descriptor))
            {
                return descriptor.Factory();
            }
            if (fallbackFactory is not null)
            {
                return fallbackFactory(key);
            }
            throw new InvalidOperationException($"No registered .NET plugin adapter found for '{pluginId}'.");
        };
    }
}
