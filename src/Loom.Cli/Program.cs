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
        "hooks" => await new HooksCommand(RunAsync).ExecuteAsync(rest),
        "doctor" => await new DoctorCommand(RunAsync).ExecuteAsync(rest),
        "tasks" => ListTasks(rest),
        "schema" => WriteSchema(rest),
        "--help" or "-h" => Help(),
        "--version" => PrintVersion(),
        _ when CSharpWorkflow.IsWorkflowFile(command) => await RunAsync(args),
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
    // The workflow reads its own options, so they're passed on as they are.
    if (args.Length > 0 && CSharpWorkflow.IsCSharp(args[0]))
    {
        return await CSharpWorkflow.RunAsync(args[0], args[1..]);
    }

    var options = CommandLineParser.ParseRun(args);

    if (options.Run.Help)
    {
        PrintUsage();
        return 0;
    }

    if (CSharpWorkflow.IsCSharp(options.ProjectFile!))
    {
        throw new LoomException($"Put a C# workflow's file before its options: loom run {options.ProjectFile} [options].");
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

    var tasks = RegisterTasks(BuiltInTasks.All(), LoadPluginTasks(workingDirectory, options.PluginDirectories, logger), logger);
    var workflow = Workflow.FromProject(project, tasks);
    return await workflow.RunAsync(options.Run with { WorkingDirectory = workingDirectory }, logger: null);
}

static int ListTasks(string[] args)
{
    var options = CommandLineParser.ParseTasks(args);
    using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole(o => o.SingleLine = true));
    var logger = loggerFactory.CreateLogger("loom");

    var builtIn = BuiltInTasks.All();
    var builtInNames = new HashSet<string>(builtIn.Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
    var registry = RegisterTasks(builtIn, LoadPluginTasks(Directory.GetCurrentDirectory(), options.PluginDirectories, logger), options.TaskName is null ? logger : null);

    if (options.TaskName is null)
    {
        Console.Write(TaskHelp.List(registry.Tasks, builtInNames));
        return 0;
    }

    if (!registry.HasName(options.TaskName))
    {
        throw new LoomException($"Unknown task '{options.TaskName}'. Run 'loom tasks' to list them.");
    }

    Console.Write(TaskHelp.Describe(registry.Resolve(options.TaskName)));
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

    // Without the names that two tasks have, which a workflow can't use.
    var registry = RegisterTasks(BuiltInTasks.All(), LoadPluginTasks(Directory.GetCurrentDirectory(), options.PluginDirectories, logger), logger);
    var schema = LoomSchema.GenerateText(registry.Tasks);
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

// Tasks with the same name only stop a workflow that uses the name, so for the rest it's a warning.
static TaskRegistry RegisterTasks(IEnumerable<ITask> builtIn, IEnumerable<ITask> plugins, ILogger? logger)
{
    var registry = new TaskRegistry(builtIn.Concat(plugins));
    foreach (var clash in registry.Clashes)
    {
        logger?.LogWarning("{Clash} Until then, no step can use the name.", clash);
    }

    return registry;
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
    var version = LoomVersion.Full;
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
          loom run <file> [options]           Run a workflow: a *.loom.json project file, or a C# one
                                              (*.loom.cs), which needs the .NET 10 SDK
          loom <file> [options]               The same, for a file ending in .json or .cs
          loom hooks install [<file>...]      Set up git hooks that run the workflows' targets, for this clone,
                                              keeping those already installed (--force: replace another tool's)
          loom hooks uninstall                Remove them
          loom hooks list [<file>...]         Show the workflows' hooks and whether they're installed
          loom hooks run <hook> [<file>]      Run a hook's targets, as git would
                                              (--verbose: with all their output)
          loom doctor [<file>] [options]      Check that this machine has what a workflow needs: programs, the
                                              .NET SDK, parameters and git hooks (--target <name>: for that
                                              target; --json: for tools)
          loom tasks [--plugins <dir>]        List registered tasks (built-in and plugin) with what each does
          loom tasks <task> [--plugins <dir>] Show what a task does and the inputs it takes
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

        For a project file, relative paths are resolved from its directory unless --working-directory is given.
        For a C# workflow, which 'loom run' starts with 'dotnet run', they're resolved from the current directory.
        It takes the options above except --plugins, as its own version of Loom has them; put them after the file.
        """);
}
