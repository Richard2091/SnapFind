using System.Reflection;
using System.Runtime.Loader;

namespace SnapFind.Core.Plugins;

/// <summary>
/// Isolated load context for a third-party plugin folder. Private dependencies resolve from the plugin's own
/// directory (via its .deps.json when present), while the SDK contract assembly is always shared with the host
/// so <see cref="SnapFind.PluginSdk.ISnapFindPlugin"/> keeps a single type identity.
/// Runtime unload / hot reload is a v1.1 feature, so the context is not collectible.
/// </summary>
public sealed class PluginLoadContext : AssemblyLoadContext
{
    private static readonly HashSet<string> SharedAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "SnapFind.PluginSdk"
    };

    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _pluginDirectory;

    public PluginLoadContext(string pluginAssemblyPath)
        : base(name: $"SnapFindPlugin:{Path.GetFileNameWithoutExtension(pluginAssemblyPath)}", isCollectible: false)
    {
        _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
        _pluginDirectory = Path.GetDirectoryName(Path.GetFullPath(pluginAssemblyPath))!;
    }

    public static bool IsSharedAssembly(AssemblyName name) => name.Name is not null && SharedAssemblies.Contains(name.Name);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (IsSharedAssembly(assemblyName))
        {
            return null; // Defer to the host's default context.
        }

        string? path = _resolver.ResolveAssemblyToPath(assemblyName);
        if (path is null && assemblyName.Name is not null)
        {
            string probe = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
            if (File.Exists(probe))
            {
                path = probe;
            }
        }

        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        string? path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }
}
