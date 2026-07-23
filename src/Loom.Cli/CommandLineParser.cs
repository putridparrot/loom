using Loom.Core;

namespace Loom.Cli;

internal sealed class RunOptions
{
    public required string ProjectFile { get; init; }

    /// <summary>Base directory for relative paths referenced by the project file. Defaults to the project file's own directory.</summary>
    public string? WorkingDirectory { get; init; }

    public string? OnlyTask { get; init; }

    public bool Verbose { get; init; }

    public bool DryRun { get; init; }

    /// <summary>Overrides auto-detection (the <c>TF_BUILD</c> environment variable) of whether to emit Azure Pipelines logging commands: <c>--ado</c> forces on, <c>--no-ado</c> forces off.</summary>
    public bool? AzureDevOps { get; init; }

    /// <summary>Extra directories to scan for plugin task assemblies, in addition to the default "loom-plugins" next to the project file.</summary>
    public List<string> PluginDirectories { get; init; } = new();

    public Dictionary<string, string> VariableOverrides { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

internal static class CommandLineParser
{
    public static RunOptions ParseRun(string[] args)
    {
        string? projectFile = null;
        string? workingDirectory = null;
        string? onlyTask = null;
        var verbose = false;
        var dryRun = false;
        bool? azureDevOps = null;
        var pluginDirectories = new List<string>();
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--environment":
                    overrides["environment"] = RequireValue(args, ref i, "--environment");
                    break;

                case "--set":
                    var assignment = RequireValue(args, ref i, "--set");
                    var separatorIndex = assignment.IndexOf('=');
                    if (separatorIndex <= 0)
                    {
                        throw new LoomException($"--set expects 'key=value', got '{assignment}'.");
                    }

                    overrides[assignment[..separatorIndex]] = assignment[(separatorIndex + 1)..];
                    break;

                case "--task":
                    onlyTask = RequireValue(args, ref i, "--task");
                    break;

                case "--working-directory":
                    workingDirectory = RequireValue(args, ref i, "--working-directory");
                    break;

                case "--verbose":
                    verbose = true;
                    break;

                case "--dry-run":
                    dryRun = true;
                    break;

                case "--ado":
                    azureDevOps = true;
                    break;

                case "--no-ado":
                    azureDevOps = false;
                    break;

                case "--plugins":
                    pluginDirectories.Add(RequireValue(args, ref i, "--plugins"));
                    break;

                default:
                    if (projectFile is not null)
                    {
                        throw new LoomException($"Unexpected argument '{args[i]}'.");
                    }

                    projectFile = args[i];
                    break;
            }
        }

        if (projectFile is null)
        {
            throw new LoomException("Usage: loom run <project-file> [--environment <name>] [--set key=value] [--task <task>] [--working-directory <dir>] [--verbose]");
        }

        return new RunOptions
        {
            ProjectFile = projectFile,
            WorkingDirectory = workingDirectory is null ? null : Path.GetFullPath(workingDirectory),
            OnlyTask = onlyTask,
            Verbose = verbose,
            DryRun = dryRun,
            AzureDevOps = azureDevOps,
            PluginDirectories = pluginDirectories,
            VariableOverrides = overrides,
        };
    }

    private static string RequireValue(string[] args, ref int index, string optionName)
    {
        if (index + 1 >= args.Length)
        {
            throw new LoomException($"Option '{optionName}' requires a value.");
        }

        index++;
        return args[index];
    }
}
