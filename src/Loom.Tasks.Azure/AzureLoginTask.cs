using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Azure;

/// <summary>
/// Signs the Azure CLI in as a service principal, such as a build's SPN, so later steps that run
/// <c>az</c> (<c>acr-login</c>, or <c>exec</c>) act as it. Give exactly one credential: a client
/// secret, a certificate file, or a federated token (workload identity federation) inline or in a
/// file. A secret or token never goes on a command line: it is written to a temporary file only
/// the current user can read, handed to <c>az</c> as <c>@file</c>, and deleted straight after.
/// </summary>
/// <remarks>
/// Inside Azure Pipelines' <c>AzureCLI@2</c> task, <c>az</c> is already signed in with the service
/// connection, so this isn't needed there. The sign-in is stored in the Azure CLI's profile
/// (<c>~/.azure</c>, or <c>AZURE_CONFIG_DIR</c>), and so replaces any sign-in already there.
/// </remarks>
[TaskDescription("Signs the Azure CLI in as a service principal (az login --service-principal) with a client secret, a certificate or a federated token, without putting the secret on a command line, so later az steps act as it.")]
public sealed class AzureLoginTask : ITask, IRunsPrograms
{
    private static readonly string[] InputNames =
        ["clientId", "tenantId", "clientSecret", "certificateFile", "federatedToken", "federatedTokenFile", "subscription", "allowNoSubscriptions", "environmentVariables"];

    public string Name => "azure-login";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["az"];

    /// <summary>The service principal's application (client) id. Required.</summary>
    [TaskInput(Required = true, Description = "The service principal's application (client) id.")]
    public InputString ClientId { get; init; }

    /// <summary>The Microsoft Entra tenant id or domain. Required.</summary>
    [TaskInput(Required = true, Description = "The Microsoft Entra tenant id or domain.")]
    public InputString TenantId { get; init; }

    /// <summary>A client secret; use a secret variable, e.g. <c>$(spn_secret)</c>.</summary>
    [TaskInput(Description = "A client secret; use a secret variable, e.g. $(spn_secret). Give exactly one of clientSecret, certificateFile, federatedToken and federatedTokenFile.")]
    public InputString ClientSecret { get; init; }

    /// <summary>A PEM file holding the certificate and its private key, relative to the working directory.</summary>
    [TaskInput(Description = "A PEM file holding the certificate and its private key, relative to the working directory.")]
    public InputString CertificateFile { get; init; }

    /// <summary>A federated token (an OIDC token from the CI system), for workload identity federation; use a secret variable.</summary>
    [TaskInput(Description = "A federated token (an OIDC token from the CI system) for workload identity federation; use a secret variable.")]
    public InputString FederatedToken { get; init; }

    /// <summary>A file holding a federated token, e.g. <c>$(AZURE_FEDERATED_TOKEN_FILE)</c>, relative to the working directory.</summary>
    [TaskInput(Description = "A file holding a federated token, relative to the working directory.")]
    public InputString FederatedTokenFile { get; init; }

    /// <summary>A subscription name or id to make current afterwards (<c>az account set</c>).</summary>
    [TaskInput(Description = "A subscription name or id to make current afterwards (az account set).")]
    public InputString Subscription { get; init; }

    /// <summary>Sign in even when the service principal has no subscriptions, e.g. one that can only push to a registry.</summary>
    [TaskInput(Description = "Sign in even when the service principal can see no subscriptions, e.g. one that can only push to a registry.")]
    public bool? AllowNoSubscriptions { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>az</c>, e.g. <c>AZURE_CONFIG_DIR=...</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for az, e.g. AZURE_CONFIG_DIR to keep this sign-in apart from your own.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, InputNames);
        var clientId = options.GetRequired("clientId", ClientId);
        var tenantId = options.GetRequired("tenantId", TenantId);
        var environment = options.GetEnvironment("environmentVariables", EnvironmentVariables);

        var credentials = new (string Name, string? Value)[]
        {
            ("clientSecret", options.GetOptional("clientSecret", ClientSecret)),
            ("certificateFile", options.GetOptional("certificateFile", CertificateFile)),
            ("federatedToken", options.GetOptional("federatedToken", FederatedToken)),
            ("federatedTokenFile", options.GetOptional("federatedTokenFile", FederatedTokenFile)),
        }.Where(credential => credential.Value is not null).ToList();

        if (credentials.Count != 1)
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}': give exactly one of clientSecret, certificateFile, federatedToken and federatedTokenFile"
                + (credentials.Count == 0 ? "." : $", not {string.Join(" and ", credentials.Select(credential => credential.Name))}."));
        }

        var (kind, value) = credentials[0];
        var arguments = new List<string> { "login", "--service-principal", "--username", clientId, "--tenant", tenantId };
        string? secretDirectory = null;
        try
        {
            switch (kind)
            {
                case "clientSecret":
                    secretDirectory = WriteSecretFile(value!, out var secretFile);
                    arguments.AddRange(["--password", "@" + secretFile]);
                    break;
                case "federatedToken":
                    secretDirectory = WriteSecretFile(value!, out var tokenFile);
                    arguments.AddRange(["--federated-token", "@" + tokenFile]);
                    break;
                case "certificateFile":
                    arguments.AddRange(["--certificate", ExistingFile(context, kind, value!)]);
                    break;
                default:
                    arguments.AddRange(["--federated-token", "@" + ExistingFile(context, kind, value!)]);
                    break;
            }

            if (options.GetBool("allowNoSubscriptions", AllowNoSubscriptions))
            {
                arguments.Add("--allow-no-subscriptions");
            }

            arguments.AddRange(["--output", "none"]);
            await AzureCli.RunAsync(context, "az login", arguments, environment, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (secretDirectory is not null)
            {
                Directory.Delete(secretDirectory, recursive: true);
            }
        }

        context.Workflow.Logger.LogInformation("Signed in to Azure as service principal {ClientId} (tenant {TenantId}).", clientId, tenantId);

        if (options.GetOptional("subscription", Subscription) is { } subscription)
        {
            await AzureCli.RunAsync(context, "az account set", ["account", "set", "--subscription", subscription], environment, cancellationToken).ConfigureAwait(false);
            context.Workflow.Logger.LogInformation("Using subscription {Subscription}.", subscription);
        }
    }

    private static string ExistingFile(StepContext context, string input, string path)
    {
        var fullPath = Path.GetFullPath(Path.Combine(context.Workflow.WorkingDirectory, path));
        return File.Exists(fullPath)
            ? fullPath
            : throw new LoomTaskException($"Step '{context.DisplayName}': {input} '{path}' doesn't exist.");
    }

    /// <summary>Writes <paramref name="value"/> to a new file in a new directory only this user can read; returns the directory, to delete.</summary>
    private static string WriteSecretFile(string value, out string file)
    {
        var directory = Directory.CreateTempSubdirectory("loom-az-").FullName;
        file = Path.Combine(directory, "secret");
        if (OperatingSystem.IsWindows())
        {
            // A new folder under the user's own temp folder, which other users can't read.
            File.WriteAllText(file, value);
        }
        else
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var stream = new FileStream(file, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            using var writer = new StreamWriter(stream);
            writer.Write(value);
        }

        return directory;
    }
}
