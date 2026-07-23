using System.Reflection;
using System.Runtime.Loader;

namespace Loom.Core;

/// <summary>
/// Loads one plugin assembly in isolation from the others, resolving the plugin's own
/// dependencies (from its <c>.deps.json</c>, produced by <c>dotnet build</c>/<c>publish</c>)
/// without them clashing with another plugin's - or Loom's own - copies of the same package
/// at a different version.
/// </summary>
internal sealed class PluginLoadContext(string pluginPath) : AssemblyLoadContext(isCollectible: false)
{
    private readonly AssemblyDependencyResolver _resolver = new(pluginPath);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Anything Loom's host process already has loaded - Loom.Core itself (the ITask/
        // StepContext contract), Microsoft.Extensions.Logging.Abstractions (ILogger, which
        // WorkflowContext exposes), etc. - must resolve to that exact copy, never a second
        // one of the plugin's own. `dotnet publish` copies every resolved dependency into a
        // plugin's output whether it needs its own copy or not, so the plugin will very often
        // have a Loom.Core.dll of its own sitting right next to it; if this context loaded
        // that instead of deferring to the host, the result is two non-interchangeable copies
        // of ITask, and every "is ITask" check on the plugin's own types quietly returns false
        // - the plugin's tasks vanish with no error at all. Only a dependency the host doesn't
        // already have (Newtonsoft.Json in one plugin at 12.x, a different one in another at
        // 13.x) should actually resolve to the plugin's own copy.
        if (AssemblyLoadContext.Default.Assemblies.Any(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
        return assemblyPath is not null ? LoadFromAssemblyPath(assemblyPath) : null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return libraryPath is not null ? LoadUnmanagedDllFromPath(libraryPath) : nint.Zero;
    }
}
