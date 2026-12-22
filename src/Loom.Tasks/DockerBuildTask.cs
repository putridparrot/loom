using Loom.Core;

namespace Loom.Tasks;

/// <summary>Runs <c>docker build</c> to produce an image.</summary>
[TaskDescription("Runs docker build to produce an image.")]
public sealed class DockerBuildTask : ITask
{
    public string Name => "docker-build";

    /// <summary>Defaults to <c>Dockerfile</c>.</summary>
    [TaskInput(Description = "The Dockerfile. Defaults to Dockerfile.")]
    public InputString Dockerfile { get; init; }

    /// <summary>The build context directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The build context directory. Defaults to the working directory (.).")]
    public InputString Context { get; init; }

    /// <summary>One <c>--tag</c> each. Required. The input is named <c>tag</c>.</summary>
    [TaskInput(Name = "tag", Required = true, Description = "The image names and tags, one --tag each, e.g. myregistry.azurecr.io/app:1.2.")]
    public IReadOnlyList<InputString>? Tags { get; init; }

    /// <summary>A multi-stage build target.</summary>
    [TaskInput(Description = "The stage to build in a multi-stage Dockerfile.")]
    public InputString Target { get; init; }

    /// <summary>For example <c>linux/amd64</c>.</summary>
    [TaskInput(Description = "The platform to build for, e.g. linux/amd64.")]
    public InputString Platform { get; init; }

    /// <summary><c>KEY=VALUE</c> items, one <c>--build-arg</c> each.</summary>
    [TaskInput(Description = "KEY=VALUE items, one --build-arg each.")]
    public IReadOnlyList<InputString>? BuildArgs { get; init; }

    /// <summary>Defaults to false.</summary>
    [TaskInput(Description = "Build without using cached layers. Defaults to false.")]
    public bool? NoCache { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>docker</c>, e.g. <c>DOCKER_BUILDKIT=1</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for docker, e.g. DOCKER_BUILDKIT=1.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var arguments = BuildArguments(context);
        var environment = Options(context).GetEnvironment("environmentVariables", EnvironmentVariables);

        return ProcessRunner.RunCheckedAsync(
            context, "docker build", "docker", arguments, new ProcessRunOptions { EnvironmentVariables = environment, StandardErrorIsProgress = true }, cancellationToken);
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "dockerfile", "context", "tag", "target", "platform", "buildArgs", "noCache", "environmentVariables");

    /// <summary>Separated from <see cref="ExecuteAsync"/> so it can be unit tested without the real docker CLI.</summary>
    internal List<string> BuildArguments(StepContext context)
    {
        var options = Options(context);

        var arguments = new List<string> { "build", "--file", options.Get("dockerfile", Dockerfile, "Dockerfile") };

        foreach (var tag in options.GetRequiredList("tag", Tags))
        {
            arguments.Add("--tag");
            arguments.Add(tag);
        }

        if (options.GetOptional("target", Target) is { } target)
        {
            arguments.Add("--target");
            arguments.Add(target);
        }

        if (options.GetOptional("platform", Platform) is { } platform)
        {
            arguments.Add("--platform");
            arguments.Add(platform);
        }

        if (options.GetBool("noCache", NoCache))
        {
            arguments.Add("--no-cache");
        }

        foreach (var buildArg in options.GetList("buildArgs", BuildArgs))
        {
            arguments.Add("--build-arg");
            arguments.Add(buildArg);
        }

        arguments.Add(options.Get("context", Context, "."));
        return arguments;
    }
}
