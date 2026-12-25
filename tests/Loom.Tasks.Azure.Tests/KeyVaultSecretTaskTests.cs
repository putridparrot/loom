using Loom.Core;
using Loom.Testing;

namespace Loom.Tasks.Azure.Tests;

public class KeyVaultSecretTaskTests
{
    [Fact]
    public async Task ReadsTheSecret_IntoASecretVariableNamedAfterIt()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: "\"s3cret-value\"");

        await harness.RunAsync(new KeyVaultSecretTask { Vault = "my-vault", SecretName = "db-password" });

        var request = harness.Processes.Single;
        Assert.Equal("az", request.FileName);
        Assert.Equal(["keyvault", "secret", "show", "--vault-name", "my-vault", "--name", "db-password", "--query", "value", "--output", "json"], request.Arguments);
        Assert.False(request.Options.LogStandardOutput);
        Assert.Equal("s3cret-value", harness.Variables["db-password"]);
        Assert.True(harness.IsSecret("db-password"));
        Assert.DoesNotContain(harness.Logger.Messages, m => m.Contains("s3cret-value"));
        Assert.Contains(harness.Logger.Messages, m => m.Contains("Read secret 'db-password' from my-vault into $(db-password)."));
    }

    [Fact]
    public async Task AValueGivenWithSet_IsKept_AndIsASecretToo()
    {
        var harness = new TaskHarness().WithOverride("db-password", "given-value");
        harness.Processes.RespondToProgram("az", output: "\"s3cret-value\"");

        await harness.RunAsync(new KeyVaultSecretTask { Vault = "my-vault", SecretName = "db-password" });

        Assert.Equal("given-value", harness.Variables["db-password"]);
        Assert.True(harness.IsSecret("db-password"));
    }

    [Fact]
    public async Task Variable_AndVersion_AreUsed()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: "\"v1\"");

        await harness.RunAsync(new KeyVaultSecretTask { Vault = "my-vault", SecretName = "db-password", Variable = "db_password", Version = "0123abcd" });

        Assert.Equal(["keyvault", "secret", "show", "--vault-name", "my-vault", "--name", "db-password", "--version", "0123abcd", "--query", "value", "--output", "json"], harness.Processes.Single.Arguments);
        Assert.Equal("v1", harness.Variables["db_password"]);
        Assert.False(harness.Variables.ContainsKey("db-password"));
    }

    [Theory]
    [InlineData("https://my-vault.vault.azure.net", null, "https://my-vault.vault.azure.net/secrets/db-password")]
    [InlineData("https://my-vault.vault.azure.cn/", "0123abcd", "https://my-vault.vault.azure.cn/secrets/db-password/0123abcd")]
    public async Task VaultUrl_IsReadById(string vault, string? version, string id)
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: "\"x\"");

        await harness.RunAsync(new KeyVaultSecretTask { Vault = vault, SecretName = "db-password", Version = version });

        Assert.Equal(["keyvault", "secret", "show", "--id", id, "--query", "value", "--output", "json"], harness.Processes.Single.Arguments);
    }

    [Fact]
    public async Task AMultiLineValue_IsKeptExactly()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: "\"-----BEGIN KEY-----\\nMIIB\\n-----END KEY-----\\n\"");

        await harness.RunAsync(new KeyVaultSecretTask { Vault = "v", SecretName = "key" });

        Assert.Equal("-----BEGIN KEY-----\nMIIB\n-----END KEY-----\n", harness.Variables["key"]);
    }

    [Fact]
    public async Task AzFailure_IsReportedWithWhatAzSaid()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", exitCode: 1, error: "ERROR: (SecretNotFound) A secret with (name/id) db-password was not found in this key vault.");

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new KeyVaultSecretTask { Vault = "v", SecretName = "db-password" }));

        Assert.Contains("'az keyvault secret show' exited with code 1: ERROR: (SecretNotFound)", error.Message);
        Assert.False(harness.Variables.ContainsKey("db-password"));
    }

    [Theory]
    [InlineData("not json s3cret")]
    [InlineData("{ \"value\": \"s3cret\" }")]
    [InlineData("null")]
    public async Task UnexpectedAzOutput_FailsWithoutQuotingIt(string output)
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: output);

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new KeyVaultSecretTask { Vault = "v", SecretName = "db-password" }));

        Assert.Contains("didn't give a value for 'db-password'", error.Message);
        Assert.DoesNotContain("s3cret", error.Message);
    }

    [Theory]
    [InlineData("v", "db_password", null, "isn't a Key Vault secret name")]
    [InlineData("v", "a/b", null, "isn't a Key Vault secret name")]
    [InlineData("v", "ok", "../x", "isn't a Key Vault secret version")]
    [InlineData("https://my-vault.vault.azure.net/secrets/x", "ok", null, "isn't a vault URL")]
    public async Task BadNames_AreRejectedBeforeRunningAz(string vault, string secret, string? version, string expected)
    {
        var harness = new TaskHarness();

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new KeyVaultSecretTask { Vault = vault, SecretName = secret, Version = version }));

        Assert.Contains(expected, error.Message);
        Assert.Empty(harness.Processes.Requests);
    }

    [Fact]
    public void VariablesSet_IsTheVariable_ElseTheSecretsName()
    {
        Assert.Equal(["db_password"], new KeyVaultSecretTask { Variable = "db_password", SecretName = "db-password" }.VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(["db-password"], new KeyVaultSecretTask { SecretName = "db-password" }.VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(["x"], new KeyVaultSecretTask().VariablesSet(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["secret"] = "y", ["variable"] = "x" }));
        Assert.Equal(["y"], new KeyVaultSecretTask().VariablesSet(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["secret"] = "y" }));
    }
}
