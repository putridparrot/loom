using System.Text;
using System.Text.Json;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Azure;

/// <summary>
/// Logs Docker in to an Azure Container Registry as whoever the Azure CLI is signed in as (a
/// service principal through <c>azure-login</c> or Azure Pipelines' <c>AzureCLI@2</c>, a managed
/// identity, or you), so no registry password is stored anywhere. It asks <c>az acr login
/// --expose-token</c> for a short-lived token (about three hours) and passes it to
/// <c>docker login</c> on standard input; the token never reaches the log or a command line. Then
/// <c>docker-build</c> and <c>docker-push</c> work against the registry.
/// </summary>
[TaskDescription("Logs Docker in to an Azure Container Registry with a short-lived token from the Azure CLI's signed-in identity (az acr login --expose-token), so no registry password is stored; the token never reaches the log or a command line.")]
public sealed class AcrLoginTask : ITask, IRunsPrograms
{
    /// <summary>The user name ACR expects with a token from <c>--expose-token</c>.</summary>
    internal const string TokenUser = "00000000-0000-0000-0000-000000000000";

    public string Name => "acr-login";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["az", "docker"];

    /// <summary>The registry's name, e.g. <c>myregistry</c>, or its login server, <c>myregistry.azurecr.io</c>. Required.</summary>
    [TaskInput(Required = true, Description = "The registry's name, e.g. myregistry, or its login server, myregistry.azurecr.io.")]
    public InputString Registry { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>az</c> and <c>docker</c>, e.g. <c>AZURE_CONFIG_DIR=...</c> or <c>DOCKER_CONFIG=...</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for az and docker, e.g. AZURE_CONFIG_DIR or DOCKER_CONFIG.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "registry", "environmentVariables");
        var registry = options.GetRequired("registry", Registry).Trim();
        var environment = options.GetEnvironment("environmentVariables", EnvironmentVariables);

        // az takes the registry's name; a login server's first label is that name.
        var name = registry.Split('.')[0];

        var output = new StringBuilder();
        await AzureCli.RunAsync(
            context,
            "az acr login",
            ["acr", "login", "--name", name, "--expose-token", "--output", "json"],
            environment,
            cancellationToken,
            output).ConfigureAwait(false);

        var (token, loginServer) = ReadToken(context, output.ToString());

        await ProcessRunner.RunCheckedAsync(
            context,
            "docker login",
            "docker",
            ["login", loginServer, "--username", TokenUser, "--password-stdin"],
            new ProcessRunOptions { StandardInput = token, EnvironmentVariables = environment },
            cancellationToken).ConfigureAwait(false);

        context.Workflow.Logger.LogInformation("Logged Docker in to {LoginServer}.", loginServer);
    }

    private static (string Token, string LoginServer) ReadToken(StepContext context, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("accessToken", out var token) && token.ValueKind == JsonValueKind.String && token.GetString() is { Length: > 0 } tokenText
                && root.TryGetProperty("loginServer", out var server) && server.ValueKind == JsonValueKind.String && server.GetString() is { Length: > 0 } serverText)
            {
                return (tokenText, serverText);
            }
        }
        catch (JsonException)
        {
            // Reported below, without quoting output that may hold a token.
        }

        throw new LoomTaskException($"Step '{context.DisplayName}': 'az acr login --expose-token' didn't give an accessToken and loginServer.");
    }
}
