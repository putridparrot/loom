using Loom.Core;

namespace Loom.Cli;

internal sealed class RunOptions
{
    /// <summary>Null only when <see cref="RunArguments.Help"/> is set.</summary>
    public string? ProjectFile { get; init; }

    /// <summary>The options every workflow accepts. Its working directory is null when not given.</summary>
    public required RunArguments Run { get; init; }

    /// <summary>Extra directories to scan for plugin task assemblies, in addition to the default "loom-plugins" next to the project file.</summary>
    public List<string> PluginDirectories { get; init; } = new();
}

internal sealed class SchemaOptions
{
    /// <summary>The file to write the schema to; null for standard output.</summary>
    public string? OutputFile { get; init; }

    /// <summary>Extra directories to scan for plugin task assemblies, in addition to "loom-plugins" in the current directory.</summary>
    public List<string> PluginDirectories { get; init; } = new();
}

internal sealed class TasksOptions
{
    /// <summary>The task to show in detail; null to list every task.</summary>
    public string? TaskName { get; init; }

    /// <summary>Extra directories to scan for plugin task assemblies, in addition to "loom-plugins" in the current directory.</summary>
    public List<string> PluginDirectories { get; init; } = new();
}

internal static class CommandLineParser
{
    public static SchemaOptions ParseSchema(string[] args)
    {
        string? outputFile = null;
        var pluginDirectories = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--output":
                    outputFile = ReadValue(args, ref i);
                    break;

                case "--plugins":
                    pluginDirectories.Add(ReadValue(args, ref i));
                    break;

                default:
                    throw new LoomException($"Unknown option '{args[i]}' for 'loom schema'. Usage: loom schema [--output <file>] [--plugins <dir>].");
            }
        }

        return new SchemaOptions { OutputFile = outputFile, PluginDirectories = pluginDirectories };
    }

    public static TasksOptions ParseTasks(string[] args)
    {
        string? taskName = null;
        var pluginDirectories = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--plugins":
                    pluginDirectories.Add(ReadValue(args, ref i));
                    break;

                case var argument when !argument.StartsWith('-') && taskName is null:
                    taskName = argument;
                    break;

                default:
                    throw new LoomException($"Unexpected argument '{args[i]}' for 'loom tasks'. Usage: loom tasks [<task>] [--plugins <dir>].");
            }
        }

        return new TasksOptions { TaskName = taskName, PluginDirectories = pluginDirectories };
    }

    private static string ReadValue(string[] args, ref int i) =>
        i + 1 < args.Length ? args[++i] : throw new LoomException($"Option '{args[i]}' requires a value.");

    public static RunOptions ParseRun(string[] args)
    {
        string? projectFile = null;
        var pluginDirectories = new List<string>();

        var run = RunArguments.Parse(args, (argument, readValue) =>
        {
            switch (argument)
            {
                case "--plugins":
                    pluginDirectories.Add(readValue());
                    return true;

                case "--task":
                    throw new LoomException("'--task' was replaced by '--step', which matches a step's display name or its task name.");

                case not null when !argument.StartsWith("--", StringComparison.Ordinal) && projectFile is null:
                    projectFile = argument;
                    return true;

                default:
                    return false;
            }
        });

        if (projectFile is null && !run.Help)
        {
            throw new LoomException("Usage: loom run <project-file> [options]. Run 'loom --help' for the options.");
        }

        return new RunOptions { ProjectFile = projectFile, Run = run, PluginDirectories = pluginDirectories };
    }
}
