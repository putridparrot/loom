using Loom.Cli;
using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.DotNet;
using Loom.Tasks.Git;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (args.Length == 0)
{
    PrintUsage();
    return 0;
}

var command = args[0];
var rest = args[1..];

try
{
    return command switch
    {
        "run" => await RunAsync(rest),
        "tasks" => ListTasks(rest),
        "--help" or "-h" => Help(),
        _ => throw new LoomException($"Unknown command '{command}'. Run 'loom --help' for usage."),
    };
}
catch (LoomException ex)
{
    Console.Error.WriteLine($"loom: {ex.Message}");
    return 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"loom: unexpected error: {ex}");
    return 2;
}

static async Task<int> RunAsync(string[] args)
{
    var options = CommandLineParser.ParseRun(args);

    var projectFilePath = Path.GetFullPath(options.ProjectFile);
    var project = LoomProjectLoader.Load(projectFilePath);
    var workingDirectory = options.WorkingDirectory ?? Path.GetDirectoryName(projectFilePath)!;

    using var loggerFactory = LoggerFactory.Create(builder => builder
        .AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "HH:mm:ss ";
        })
        .SetMinimumLevel(options.Verbose ? LogLevel.Debug : LogLevel.Information));

    var logger = loggerFactory.CreateLogger("loom");

    var services = NewBuiltInServiceCollection();
    foreach (var pluginTask in LoadPluginTasks(workingDirectory, options.PluginDirectories, logger))
    {
        services.AddSingleton<ITask>(pluginTask);
    }

    var provider = services
        .AddSingleton<ITaskRegistry, TaskRegistry>()
        .AddSingleton<WorkflowRunner>()
        .BuildServiceProvider();

    var workflow = new WorkflowContext
    {
        WorkingDirectory = workingDirectory,
        Logger = logger,
        VariableOverrides = options.VariableOverrides,
    };

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cancellation.Cancel();
    };

    var runner = provider.GetRequiredService<WorkflowRunner>();
    await runner.RunAsync(project, workflow, options.OnlyTask, options.DryRun, options.AzureDevOps, cancellation.Token);

    if (!options.DryRun)
    {
        logger.LogInformation("Workflow completed successfully.");
    }

    return 0;
}

static int ListTasks(string[] args)
{
    var pluginDirectories = ParsePluginDirectories(args);
    using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole(o => o.SingleLine = true));
    var logger = loggerFactory.CreateLogger("loom");

    var builtInNames = new HashSet<string>(
        NewBuiltInServiceCollection().BuildServiceProvider().GetServices<ITask>().Select(t => t.Name),
        StringComparer.OrdinalIgnoreCase);

    var services = NewBuiltInServiceCollection();
    foreach (var pluginTask in LoadPluginTasks(Directory.GetCurrentDirectory(), pluginDirectories, logger))
    {
        services.AddSingleton<ITask>(pluginTask);
    }

    var registry = services
        .AddSingleton<ITaskRegistry, TaskRegistry>()
        .BuildServiceProvider()
        .GetRequiredService<ITaskRegistry>();

    Console.WriteLine("Available tasks:");
    foreach (var name in registry.AvailableTaskNames.Order())
    {
        Console.WriteLine(builtInNames.Contains(name) ? $"  {name}" : $"  {name} (plugin)");
    }

    return 0;
}

static IServiceCollection NewBuiltInServiceCollection() => new ServiceCollection()
    .AddLoomBuiltInTasks()
    .AddDotNetTasks()
    .AddGitTasks();

static List<string> ParsePluginDirectories(string[] args)
{
    var directories = new List<string>();
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i] != "--plugins")
        {
            continue;
        }

        if (i + 1 >= args.Length)
        {
            throw new LoomException("Option '--plugins' requires a value.");
        }

        directories.Add(args[++i]);
    }

    return directories;
}

static List<ITask> LoadPluginTasks(string workingDirectory, IReadOnlyList<string> explicitDirectories, ILogger logger)
{
    var defaultDirectory = Path.GetFullPath(Path.Combine(workingDirectory, "loom-plugins"));
    var directories = new List<string> { defaultDirectory };

    foreach (var directory in explicitDirectories)
    {
        var fullPath = Path.GetFullPath(Path.IsPathRooted(directory) ? directory : Path.Combine(workingDirectory, directory));
        if (!directories.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
        {
            directories.Add(fullPath);
        }
    }

    var tasks = new List<ITask>();
    foreach (var directory in directories)
    {
        tasks.AddRange(PluginLoader.LoadFrom(directory, logger));
    }

    return tasks;
}

static int Help()
{
    PrintUsage();
    return 0;
}

static void PrintUsage()
{
    Console.WriteLine("""
        loom - a pluggable task runner for environment config, build, test, and deploy workflows

        Usage:
          loom run <project-file> [options]   Run a workflow defined in a *.loom.json project file
          loom tasks [--plugins <dir>]        List registered task names (built-in and plugin)
          loom --help                         Show this help

        Options for 'run':
          --environment <name>         Shorthand for --set environment=<name>
          --set <key=value>            Override or set a project variable (repeatable)
          --task <task-name>           Run only steps that use this task
          --working-directory <dir>    Base directory for relative paths (default: the project file's directory)
          --verbose                    Enable debug-level logging
          --dry-run                    Print the resolved step list without executing anything
          --ado / --no-ado             Force Azure Pipelines logging commands on/off (default: auto-detect via TF_BUILD)
          --plugins <dir>               Extra directory to scan for plugin task assemblies (repeatable).
                                         "loom-plugins" next to the project file is always scanned too.
        """);
}
