using Loom.Cli;
using Loom.Core;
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
        "schema" => WriteSchema(rest),
        "--help" or "-h" => Help(),
        "--version" => PrintVersion(),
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

    if (options.Run.Help)
    {
        PrintUsage();
        return 0;
    }

    var projectFilePath = Path.GetFullPath(options.ProjectFile!);
    var project = LoomProjectLoader.Load(projectFilePath);
    var workingDirectory = options.Run.WorkingDirectory ?? Path.GetDirectoryName(projectFilePath)!;

    // Only for loading plugins: the run logs through its own logger, named after the project.
    // On stderr, so a plugin warning doesn't end up in the output of --list --json.
    using var loggerFactory = LoggerFactory.Create(builder => builder
        .AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "HH:mm:ss ";
        })
        .AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace)
        .SetMinimumLevel(options.Run.Verbose ? LogLevel.Debug : LogLevel.Information));

    var logger = loggerFactory.CreateLogger("loom");

    var services = BuiltInTasks.NewServiceCollection();
    foreach (var pluginTask in LoadPluginTasks(workingDirectory, options.PluginDirectories, logger))
    {
        services.AddSingleton<ITask>(pluginTask);
    }

    var tasks = services
        .AddSingleton<ITaskRegistry, TaskRegistry>()
        .BuildServiceProvider()
        .GetRequiredService<ITaskRegistry>();

    var workflow = Workflow.FromProject(project, tasks);
    return await workflow.RunAsync(options.Run with { WorkingDirectory = workingDirectory }, logger: null);
}

static int ListTasks(string[] args)
{
    var pluginDirectories = ParsePluginDirectories(args);
    using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole(o => o.SingleLine = true));
    var logger = loggerFactory.CreateLogger("loom");

    var builtInNames = new HashSet<string>(BuiltInTasks.All().Select(t => t.Name), StringComparer.OrdinalIgnoreCase);

    var services = BuiltInTasks.NewServiceCollection();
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

static int WriteSchema(string[] args)
{
    var options = CommandLineParser.ParseSchema(args);

    // Logs go to stderr, so a schema written to stdout stays valid JSON.
    using var loggerFactory = LoggerFactory.Create(builder => builder
        .AddSimpleConsole(o => o.SingleLine = true)
        .AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace));
    var logger = loggerFactory.CreateLogger("loom");

    // Building the registry rejects two tasks with the same name, as 'loom run' would.
    var tasks = BuiltInTasks.All().Concat(LoadPluginTasks(Directory.GetCurrentDirectory(), options.PluginDirectories, logger)).ToList();
    _ = new TaskRegistry(tasks);

    var schema = LoomSchema.GenerateText(tasks);
    if (options.OutputFile is null)
    {
        Console.Out.Write(schema);
    }
    else
    {
        var path = Path.GetFullPath(options.OutputFile);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, schema);
        Console.Error.WriteLine($"Wrote {path}");
    }

    return 0;
}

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

// The informational version is e.g. "0.2.0+<commit>"; a short commit is plenty to identify a build.
static int PrintVersion()
{
    var version = typeof(Workflow).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
        .FirstOrDefault()?.InformationalVersion ?? "unknown";

    var plus = version.IndexOf('+');
    Console.WriteLine(plus >= 0 && version.Length > plus + 8 ? version[..(plus + 8)] : version);
    return 0;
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
          loom schema [--output <file>] [--plugins <dir>]
                                              Write a JSON schema for *.loom.json files, covering the
                                              registered tasks' inputs (to standard output by default)
          loom --help                         Show this help
          loom --version                      Show Loom's version

        Options for 'run':
        """);
    Console.WriteLine(RunArguments.OptionsHelp);
    Console.WriteLine("""
          --plugins <dir>              Extra directory to scan for plugin task assemblies (repeatable).
                                       "loom-plugins" next to the project file is always scanned too.

        For 'run', relative paths are resolved from the project file's directory unless --working-directory is given.
        """);
}
