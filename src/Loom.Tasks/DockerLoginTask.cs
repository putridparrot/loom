using Loom.Core;

namespace Loom.Tasks;

/// <summary>
/// Runs <c>docker login</c>, passing the password on standard input (<c>--password-stdin</c>) so it
/// never appears on a command line. Give the password as a secret variable, e.g. <c>$(registry_password)</c>,
/// so it is also redacted from the log.
/// </summary>
public sealed class DockerLoginTask : ITask
{
    public string Name => "docker-login";

    /// <summary>The registry, e.g. <c>myregistry.azurecr.io</c> or <c>ghcr.io</c>. Defaults to Docker Hub.</summary>
    public InputString Registry { get; init; }

    /// <summary>Required.</summary>
    [TaskInput(Required = true)]
    public InputString Username { get; init; }

    /// <summary>The password or access token. Required.</summary>
    [TaskInput(Required = true)]
    public InputString Password { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>docker</c>, e.g. <c>DOCKER_CONFIG=...</c>.</summary>
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "registry", "username", "password", "environmentVariables");
        var password = options.GetRequired("password", Password);

        await ProcessRunner.RunCheckedAsync(
            context,
            "docker login",
            "docker",
            BuildArguments(options),
            new ProcessRunOptions
            {
                StandardInput = password,
                EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables),
            },
            cancellationToken).ConfigureAwait(false);
    }

    internal List<string> BuildArguments(StepContext context) =>
        BuildArguments(new TaskOptions(context, "registry", "username", "password", "environmentVariables"));

    private List<string> BuildArguments(TaskOptions options)
    {
        var arguments = new List<string> { "login", "--username", options.GetRequired("username", Username), "--password-stdin" };
        if (options.GetOptional("registry", Registry) is { } registry)
        {
            arguments.Add(registry);
        }

        return arguments;
    }
}
