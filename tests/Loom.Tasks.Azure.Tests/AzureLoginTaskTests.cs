using Loom.Core;
using Loom.Testing;

namespace Loom.Tasks.Azure.Tests;

public sealed class AzureLoginTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-azure-login-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private TaskHarness NewHarness() => new TaskHarness().InDirectory(_root);

    [Fact]
    public async Task ClientSecret_IsPassedInATemporaryFile_NeverOnTheCommandLine()
    {
        string? secretFile = null;
        string? secretSeen = null;
        var harness = NewHarness().WithSecret("spn_secret", "s3cret-value");
        harness.Processes.Respond(request =>
        {
            var password = request.Arguments[request.Arguments.ToList().IndexOf("--password") + 1];
            secretFile = password[1..];
            secretSeen = File.ReadAllText(secretFile);
            return true;
        });

        await harness.RunAsync(new AzureLoginTask { ClientId = "app-id", TenantId = "tenant-id", ClientSecret = "$(spn_secret)" });

        var request = harness.Processes.Single;
        Assert.Equal("az", request.FileName);
        Assert.Equal(["login", "--service-principal", "--username", "app-id", "--tenant", "tenant-id", "--password", "@" + secretFile, "--output", "none"], request.Arguments);
        Assert.Equal("s3cret-value", secretSeen);
        Assert.DoesNotContain(request.Arguments, argument => argument.Contains("s3cret-value"));
        Assert.False(File.Exists(secretFile), "The secret file is deleted after az login.");
        Assert.False(Directory.Exists(Path.GetDirectoryName(secretFile)));
        Assert.False(request.Options.LogStandardOutput);
        Assert.Contains(harness.Logger.Messages, m => m.Contains("Signed in to Azure as service principal app-id (tenant tenant-id)"));
    }

    [Fact]
    public async Task ClientSecret_FileIsDeleted_EvenWhenLoginFails()
    {
        string? secretFile = null;
        var harness = NewHarness();
        harness.Processes.Respond(
            request =>
            {
                secretFile = request.Arguments[request.Arguments.ToList().IndexOf("--password") + 1][1..];
                return true;
            },
            exitCode: 1,
            error: "ERROR: AADSTS7000215: Invalid client secret provided.");

        var error = await Assert.ThrowsAsync<LoomTaskException>(() =>
            harness.RunAsync(new AzureLoginTask { ClientId = "app-id", TenantId = "tenant-id", ClientSecret = "wrong" }));

        Assert.Contains("'az login' exited with code 1: ERROR: AADSTS7000215", error.Message);
        Assert.False(File.Exists(secretFile));
    }

    [Fact]
    public async Task FederatedToken_IsPassedInATemporaryFile()
    {
        string? tokenSeen = null;
        var harness = NewHarness();
        harness.Processes.Respond(request =>
        {
            tokenSeen = File.ReadAllText(request.Arguments[request.Arguments.ToList().IndexOf("--federated-token") + 1][1..]);
            return true;
        });

        await harness.RunAsync(new AzureLoginTask { ClientId = "app-id", TenantId = "tenant-id", FederatedToken = "eyJ.token" });

        Assert.Equal("eyJ.token", tokenSeen);
        Assert.DoesNotContain("--password", harness.Processes.Single.Arguments);
    }

    [Fact]
    public async Task FederatedTokenFile_AndCertificateFile_ArePassedAsTheyAre()
    {
        File.WriteAllText(Path.Combine(_root, "token.jwt"), "eyJ");
        File.WriteAllText(Path.Combine(_root, "spn.pem"), "-----BEGIN-----");
        var harness = NewHarness();

        await harness.RunAsync(new AzureLoginTask { ClientId = "a", TenantId = "t", FederatedTokenFile = "token.jwt" });
        await harness.RunAsync(new AzureLoginTask { ClientId = "a", TenantId = "t", CertificateFile = "spn.pem", AllowNoSubscriptions = true });

        Assert.Equal(
            [
                $"az login --service-principal --username a --tenant t --federated-token @{Path.Combine(_root, "token.jwt")} --output none",
                $"az login --service-principal --username a --tenant t --certificate {Path.Combine(_root, "spn.pem")} --allow-no-subscriptions --output none",
            ],
            harness.Processes.Requests.Select(request => string.Join(' ', request.Arguments.Prepend(request.FileName))));
    }

    [Fact]
    public async Task MissingCredentialFile_Fails()
    {
        var error = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewHarness().RunAsync(new AzureLoginTask { ClientId = "a", TenantId = "t", CertificateFile = "missing.pem" }));

        Assert.Contains("certificateFile 'missing.pem' doesn't exist", error.Message);
    }

    [Fact]
    public async Task Subscription_IsMadeCurrentAfterwards()
    {
        var harness = NewHarness();

        await harness.RunAsync(new AzureLoginTask { ClientId = "a", TenantId = "t", ClientSecret = "x", Subscription = "Build" });

        Assert.Equal(["account", "set", "--subscription", "Build"], harness.Processes.Requests[1].Arguments);
    }

    [Fact]
    public async Task EnvironmentVariables_AreSetForAz()
    {
        var harness = NewHarness();

        await harness.RunAsync(new AzureLoginTask { ClientId = "a", TenantId = "t", ClientSecret = "x", EnvironmentVariables = ["AZURE_CONFIG_DIR=/tmp/az"] });

        Assert.Equal("/tmp/az", harness.Processes.Single.Options.EnvironmentVariables!["AZURE_CONFIG_DIR"]);
    }

    [Theory]
    [InlineData(false, false, "give exactly one of clientSecret, certificateFile, federatedToken and federatedTokenFile.")]
    [InlineData(true, true, "not clientSecret and federatedToken.")]
    public async Task ExactlyOneCredential_IsRequired(bool secret, bool token, string expected)
    {
        var task = new AzureLoginTask
        {
            ClientId = "a",
            TenantId = "t",
            ClientSecret = secret ? "x" : default,
            FederatedToken = token ? "y" : default,
        };

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => NewHarness().RunAsync(task));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task ClientIdAndTenant_AreRequired()
    {
        var error = await Assert.ThrowsAsync<LoomTaskException>(() => NewHarness().RunAsync(new AzureLoginTask { TenantId = "t", ClientSecret = "x" }));

        Assert.Contains("clientId", error.Message);
    }
}
