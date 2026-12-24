using Loom.Core;

namespace Loom.Tasks;

/// <summary>
/// Runs <c>docker compose up --detach</c>, by default waiting until every service is running and
/// healthy (<c>--wait</c>), so the next step can use them. Pair it with <see cref="DockerComposeDownTask"/>
/// in a <c>Finally</c>, so the services are stopped even when a step fails.
/// </summary>
[TaskDescription("Runs docker compose up in the background, by default waiting until every service is running and healthy. Pair it with docker-compose-down in finally, so the services stop even when a step fails.")]
public sealed class DockerComposeUpTask : ITask, IRunsPrograms
{
    public string Name => "docker-compose-up";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["docker"];

    /// <summary>Compose files, one <c>--file</c> each. Defaults to the one <c>docker compose</c> finds (<c>compose.yaml</c>). The input is named <c>file</c>.</summary>
    [TaskInput(Name = "file", Description = "Compose files, one --file each. Defaults to the one docker compose finds (compose.yaml).")]
    public IReadOnlyList<InputString>? Files { get; init; }

    /// <summary>The project name (<c>--project-name</c>), so several runs on one machine don't share containers.</summary>
    [TaskInput(Description = "The compose project name, so several runs on one machine don't share containers.")]
    public InputString ProjectName { get; init; }

    /// <summary>Only these services (and what they depend on). Defaults to all of them. The input is named <c>service</c>.</summary>
    [TaskInput(Name = "service", Description = "Only start these services and what they depend on. Defaults to all of them.")]
    public IReadOnlyList<InputString>? Services { get; init; }

    /// <summary>Wait for the services to be running and healthy. Defaults to true.</summary>
    [TaskInput(Description = "Wait until the services are running and healthy. Defaults to true.")]
    public bool? Wait { get; init; }

    /// <summary>Build images first (<c>--build</c>). Defaults to false.</summary>
    [TaskInput(Description = "Build images before starting (--build). Defaults to false.")]
    public bool? Build { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>docker</c>, which compose files can use as <c>${KEY}</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for docker, which compose files can use as ${KEY}.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = Options(context);
        return ProcessRunner.RunCheckedAsync(
            context,
            "docker compose up",
            "docker",
            BuildArguments(options),
            new ProcessRunOptions { EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables), StandardErrorIsProgress = true },
            cancellationToken);
    }

    internal List<string> BuildArguments(StepContext context) => BuildArguments(Options(context));

    private List<string> BuildArguments(TaskOptions options)
    {
        var arguments = DockerCompose.Start(options, Files, ProjectName);
        arguments.AddRange(["up", "--detach"]);
        if (options.GetBool("wait", Wait, defaultValue: true))
        {
            arguments.Add("--wait");
        }

        if (options.GetBool("build", Build))
        {
            arguments.Add("--build");
        }

        arguments.AddRange(options.GetList("service", Services));
        return arguments;
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "file", "projectName", "service", "wait", "build", "environmentVariables");
}

/// <summary>Runs <c>docker compose down</c>, stopping and removing what <see cref="DockerComposeUpTask"/> started.</summary>
[TaskDescription("Runs docker compose down, stopping and removing what docker-compose-up started.")]
public sealed class DockerComposeDownTask : ITask, IRunsPrograms
{
    public string Name => "docker-compose-down";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["docker"];

    /// <summary>The same compose files as <c>docker-compose-up</c>. The input is named <c>file</c>.</summary>
    [TaskInput(Name = "file", Description = "The same compose files as docker-compose-up.")]
    public IReadOnlyList<InputString>? Files { get; init; }

    /// <summary>The same project name as <c>docker-compose-up</c>, if it had one.</summary>
    [TaskInput(Description = "The same project name as docker-compose-up, if it had one.")]
    public InputString ProjectName { get; init; }

    /// <summary>Also remove the services' volumes (<c>--volumes</c>), e.g. a test database's data. Defaults to false.</summary>
    [TaskInput(Description = "Also remove the services' volumes, e.g. a test database's data. Defaults to false.")]
    public bool? Volumes { get; init; }

    /// <summary>Also remove containers for services no longer in the compose files (<c>--remove-orphans</c>). Defaults to false.</summary>
    [TaskInput(Description = "Also remove containers for services no longer in the compose files. Defaults to false.")]
    public bool? RemoveOrphans { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>docker</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for docker.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = Options(context);
        return ProcessRunner.RunCheckedAsync(
            context,
            "docker compose down",
            "docker",
            BuildArguments(options),
            new ProcessRunOptions { EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables), StandardErrorIsProgress = true },
            cancellationToken);
    }

    internal List<string> BuildArguments(StepContext context) => BuildArguments(Options(context));

    private List<string> BuildArguments(TaskOptions options)
    {
        var arguments = DockerCompose.Start(options, Files, ProjectName);
        arguments.Add("down");
        if (options.GetBool("volumes", Volumes))
        {
            arguments.Add("--volumes");
        }

        if (options.GetBool("removeOrphans", RemoveOrphans))
        {
            arguments.Add("--remove-orphans");
        }

        return arguments;
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "file", "projectName", "volumes", "removeOrphans", "environmentVariables");
}

internal static class DockerCompose
{
    /// <summary><c>compose</c> with its global options, which come before the subcommand.</summary>
    public static List<string> Start(TaskOptions options, IReadOnlyList<InputString>? files, InputString projectName)
    {
        var arguments = new List<string> { "compose" };
        foreach (var file in options.GetList("file", files))
        {
            arguments.AddRange(["--file", file]);
        }

        if (options.GetOptional("projectName", projectName) is { } name)
        {
            arguments.AddRange(["--project-name", name]);
        }

        return arguments;
    }
}
