using System.Reflection;
using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>
/// Discovers and instantiates <see cref="ITask"/> implementations from compiled plugin
/// assemblies, so a task can be added to a Loom project without any access to Loom's own
/// source - just a class built against the <c>Loom.Core</c> package, dropped (with any of
/// its own dependencies, via <c>dotnet publish</c>) into a directory.
/// </summary>
public static class PluginLoader
{
    /// <summary>
    /// Loads every plugin found directly in <paramref name="directory"/> and in each of its
    /// immediate subdirectories, instantiating every public, concrete, parameterless-constructible
    /// <see cref="ITask"/> implementation found. A directory that doesn't exist yields no tasks;
    /// an assembly that fails to load, or a type that fails to instantiate, is logged and skipped
    /// rather than failing the whole load - one broken plugin shouldn't take down every other task.
    /// </summary>
    /// <remarks>
    /// A simple, dependency-free plugin can sit directly in <paramref name="directory"/>. But if
    /// two plugins each need their own (possibly different, possibly incompatible) version of the
    /// same third-party library, publishing each into its own subdirectory
    /// (<c>dotnet publish -o loom-plugins/PluginA</c>) is what keeps them from colliding: each
    /// plugin's dependencies resolve relative to its own folder, so two subfolders can each carry
    /// a same-named DLL at a different version with no conflict. Dropping both plugins' full
    /// publish output flat into one shared directory would let their same-named dependency files
    /// overwrite each other on disk before Loom ever gets a chance to load anything.
    /// </remarks>
    public static List<ITask> LoadFrom(string directory, ILogger logger)
    {
        var tasks = new List<ITask>();

        if (!Directory.Exists(directory))
        {
            return tasks;
        }

        LoadAssembliesFrom(directory, tasks, logger);

        foreach (var subdirectory in Directory.GetDirectories(directory))
        {
            LoadAssembliesFrom(subdirectory, tasks, logger);
        }

        return tasks;
    }

    private static void LoadAssembliesFrom(string directory, List<ITask> tasks, ILogger logger)
    {
        foreach (var dllPath in Directory.GetFiles(directory, "*.dll"))
        {
            Assembly assembly;
            try
            {
                assembly = new PluginLoadContext(dllPath).LoadFromAssemblyPath(dllPath);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Skipping plugin assembly '{Path}': failed to load - {Message}", dllPath, ex.Message);
                continue;
            }

            foreach (var type in GetLoadableTypes(assembly))
            {
                if (type.IsAbstract || type.IsInterface || !typeof(ITask).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
                {
                    continue;
                }

                try
                {
                    if (Activator.CreateInstance(type) is ITask task)
                    {
                        tasks.Add(task);
                        logger.LogDebug("Loaded plugin task '{TaskName}' ({Type}) from '{Path}'.", task.Name, type.FullName, dllPath);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning("Skipping plugin task '{Type}' in '{Path}': failed to instantiate - {Message}", type.FullName, dllPath, ex.Message);
                }
            }
        }
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }
}
