using Loom.Core;

namespace Loom.Tasks;

/// <summary>Runs <c>docker push</c> for each tag, e.g. after <see cref="DockerBuildTask"/>.</summary>
[TaskDescription("Runs docker push for each image, e.g. after docker-build.")]
public sealed class DockerPushTask : ITask, IRunsPrograms
{
    public string Name => "docker-push";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["docker"];

    /// <summary>The images to push, each with its registry, e.g. <c>myregistry.azurecr.io/app:1.2</c>. Required. The input is named <c>tag</c>.</summary>
    [TaskInput(Name = "tag", Required = true, Description = "The images to push, each with its registry, e.g. myregistry.azurecr.io/app:1.2.")]
    public IReadOnlyList<InputString>? Tags { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>docker</c>, e.g. <c>DOCKER_CONFIG=...</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for docker.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "tag", "environmentVariables");
        var tags = options.GetRequiredList("tag", Tags);
        var runOptions = new ProcessRunOptions { EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables) };

        foreach (var tag in tags)
        {
            await ProcessRunner.RunCheckedAsync(context, $"docker push {tag}", "docker", ["push", tag], runOptions, cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
