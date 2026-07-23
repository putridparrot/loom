using Loom.Core;

namespace Loom.Tasks;

/// <summary>Runs <c>docker build</c> to produce an image.</summary>
public sealed class DockerBuildTask : ITask
{
    public string Name => "docker-build";

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var arguments = BuildArguments(context);

        var exitCode = await ProcessRunner.RunAsync(
            "docker",
            arguments,
            context.Workflow.WorkingDirectory,
            context.Workflow.Logger,
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'docker build' exited with code {exitCode}.");
        }
    }

    /// <summary>
    /// Builds the <c>docker build</c> argument list from the step's inputs. Separated from
    /// <see cref="ExecuteAsync"/> so it can be unit tested without invoking the real docker CLI.
    /// </summary>
    internal static List<string> BuildArguments(StepContext context)
    {
        var dockerfile = context.GetInput("dockerfile", "Dockerfile");
        var buildContext = context.GetInput("context", ".");

        var arguments = new List<string> { "build", "--file", dockerfile };

        foreach (var tag in SplitCommaSeparated(context.GetRequiredInput("tag")))
        {
            arguments.Add("--tag");
            arguments.Add(tag);
        }

        var target = context.GetInputOrDefault("target");
        if (!string.IsNullOrWhiteSpace(target))
        {
            arguments.Add("--target");
            arguments.Add(target);
        }

        var platform = context.GetInputOrDefault("platform");
        if (!string.IsNullOrWhiteSpace(platform))
        {
            arguments.Add("--platform");
            arguments.Add(platform);
        }

        if (context.GetInput("noCache", "false") == "true")
        {
            arguments.Add("--no-cache");
        }

        foreach (var buildArg in SplitCommaSeparated(context.GetInputOrDefault("buildArgs")))
        {
            arguments.Add("--build-arg");
            arguments.Add(buildArg);
        }

        arguments.Add(buildContext);
        return arguments;
    }

    private static IReadOnlyList<string> SplitCommaSeparated(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
