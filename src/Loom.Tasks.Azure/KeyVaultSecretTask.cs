using System.Text;
using System.Text.Json;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Azure;

/// <summary>
/// Reads a secret from Azure Key Vault into a variable, as whoever the Azure CLI is signed in as
/// (<c>azure-login</c>, Azure Pipelines' <c>AzureCLI@2</c>, a managed identity, or you). The variable
/// is made a secret, declared or not, so its value is redacted wherever Loom logs from before it is
/// set; the value never reaches the log or a command line.
/// </summary>
/// <remarks>
/// Runs <c>az keyvault secret show</c>. The identity needs permission to read secrets: the
/// <c>Key Vault Secrets User</c> role, or a <c>get</c> secret access policy on an older vault.
/// </remarks>
[TaskDescription("Reads a secret from Azure Key Vault into a variable (az keyvault secret show), as whoever az is signed in as. The variable is made a secret, so its value is redacted wherever Loom logs.")]
public sealed class KeyVaultSecretTask : ITask, IRunsPrograms, ISetsVariables
{
    private const int MaxNameLength = 127;

    public string Name => "azure-keyvault-secret";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["az"];

    /// <summary>The vault's name, e.g. <c>my-vault</c>, or its URL, <c>https://my-vault.vault.azure.net</c> (needed outside the public Azure cloud). Required.</summary>
    [TaskInput(Required = true, Description = "The vault's name, e.g. my-vault, or its URL, https://my-vault.vault.azure.net (needed outside the public Azure cloud).")]
    public InputString Vault { get; init; }

    /// <summary>The secret's name in the vault. Required.</summary>
    [TaskInput(Name = "secret", Required = true, Description = "The secret's name in the vault: letters, digits and '-'.")]
    public InputString SecretName { get; init; }

    /// <summary>The variable to set. Defaults to the secret's name.</summary>
    [TaskInput(Description = "The variable to set, made a secret. Defaults to the secret's name.")]
    public InputString Variable { get; init; }

    /// <summary>A version of the secret to read. Defaults to the current one.</summary>
    [TaskInput(Description = "A version of the secret to read. Defaults to the current one.")]
    public InputString Version { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>az</c>, e.g. <c>AZURE_CONFIG_DIR=...</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for az, e.g. AZURE_CONFIG_DIR.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        var name = Variable.IsSet ? Variable.Template
            : inputs.GetValueOrDefault("variable") is { } variable && !string.IsNullOrWhiteSpace(variable) ? variable
            : SecretName.IsSet ? SecretName.Template
            : inputs.GetValueOrDefault("secret");
        return string.IsNullOrWhiteSpace(name) ? [] : [name.Trim()];
    }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "vault", "secret", "variable", "version", "environmentVariables");
        var vault = options.GetRequired("vault", Vault).Trim();
        var secret = options.GetRequired("secret", SecretName).Trim();
        var variable = options.Get("variable", Variable, secret).Trim();
        var version = options.GetOptional("version", Version)?.Trim();

        if (secret.Length > MaxNameLength || !secret.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{secret}' isn't a Key Vault secret name: use up to {MaxNameLength} letters, digits and '-'.");
        }

        if (version is not null && !version.All(char.IsAsciiLetterOrDigit))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{version}' isn't a Key Vault secret version: it is letters and digits only.");
        }

        var arguments = new List<string> { "keyvault", "secret", "show" };
        if (vault.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(vault, UriKind.Absolute, out var vaultUri) || vaultUri.AbsolutePath.Trim('/').Length > 0 || vaultUri.Query.Length > 0)
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': '{vault}' isn't a vault URL like https://my-vault.vault.azure.net.");
            }

            arguments.AddRange(["--id", $"https://{vaultUri.Authority}/secrets/{secret}{(version is null ? "" : "/" + version)}"]);
        }
        else
        {
            arguments.AddRange(["--vault-name", vault, "--name", secret]);
            if (version is not null)
            {
                arguments.AddRange(["--version", version]);
            }
        }

        arguments.AddRange(["--query", "value", "--output", "json"]);

        var output = new StringBuilder();
        await AzureCli.RunAsync(
            context,
            "az keyvault secret show",
            arguments,
            options.GetEnvironment("environmentVariables", EnvironmentVariables),
            cancellationToken,
            output).ConfigureAwait(false);

        context.Workflow.SetSecret(variable, ReadValue(context, secret, output.ToString()));
        context.Workflow.Logger.LogInformation("Read secret '{Secret}' from {Vault} into $({Variable}).", secret, vault, variable);
    }

    /// <summary>The value from <c>--query value --output json</c>: a JSON string, kept exactly, line breaks included.</summary>
    private static string ReadValue(StepContext context, string secret, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.String)
            {
                return document.RootElement.GetString()!;
            }
        }
        catch (JsonException)
        {
            // Reported below, without quoting output that may hold the secret.
        }

        throw new LoomTaskException($"Step '{context.DisplayName}': 'az keyvault secret show' didn't give a value for '{secret}'.");
    }
}
