namespace Loom.Core.Tests;

/// <summary>The environment's variables file: <c>loom.&lt;environment&gt;.json</c> or <c>.env</c>, read for the run's environment.</summary>
public sealed class EnvironmentFileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-environment-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_root, name), content);

    /// <summary>Runs <paramref name="workflow"/> in the test's folder and returns its <c>region</c> and <c>replicas</c> variables, and the log.</summary>
    private async Task<(int ExitCode, string? Region, string? Replicas, CapturingLogger Logger)> RunAsync(Workflow workflow, params string[] args)
    {
        string? region = null, replicas = null;
        workflow.Step("read", context =>
        {
            context.Workflow.Variables.TryGetValue("region", out region);
            context.Workflow.Variables.TryGetValue("replicas", out replicas);
        });
        var logger = new CapturingLogger();

        var exitCode = await workflow.RunAsync(RunArguments.Parse([.. args, "--working-directory", _root]), logger);
        return (exitCode, region, replicas, logger);
    }

    [Fact]
    public async Task TheEnvironmentsJsonFile_IsRead()
    {
        Write("loom.staging.json", """{ "region": "eu-west-1", "replicas": 2 }""");

        var (exitCode, region, replicas, logger) = await RunAsync(new Workflow("test"), "--environment", "staging");

        Assert.Equal(0, exitCode);
        Assert.Equal("eu-west-1", region);
        Assert.Equal("2", replicas);
        Assert.Contains(logger.Messages, m => m.Contains("Read 2 variable(s) for the 'staging' environment from loom.staging.json."));
    }

    [Fact]
    public async Task TheEnvironmentsEnvFile_IsRead()
    {
        Write("loom.prod.env", "region=us-east-1\nreplicas=6\n");

        var (_, region, replicas, _) = await RunAsync(new Workflow("test"), "--set", "environment=prod");

        Assert.Equal("us-east-1", region);
        Assert.Equal("6", replicas);
    }

    [Fact]
    public async Task OnlyTheRunsEnvironment_IsRead()
    {
        Write("loom.staging.json", """{ "region": "eu-west-1" }""");
        Write("loom.prod.json", """{ "region": "us-east-1" }""");

        var (_, region, _, _) = await RunAsync(new Workflow("test"), "--environment", "prod");

        Assert.Equal("us-east-1", region);
    }

    [Fact]
    public async Task TheWorkflowsOwnEnvironment_ChoosesTheFile()
    {
        Write("loom.dev.json", """{ "region": "local" }""");

        var (_, region, _, _) = await RunAsync(new Workflow("test").WithVariable("environment", "dev"));

        Assert.Equal("local", region);
    }

    [Fact]
    public async Task AnEnvironmentParameter_ChoosesTheFile_FromItsEnvironmentVariableOrDefault()
    {
        Write("loom.dev.json", """{ "region": "local" }""");
        Write("loom.test.json", """{ "region": "test-region" }""");

        var (_, fromDefault, _, _) = await RunAsync(new Workflow("test").WithParameter("environment", defaultValue: "dev"));

        Environment.SetEnvironmentVariable("LOOM_TEST_DEPLOY_ENV", "test");
        try
        {
            var (_, fromVariable, _, _) = await RunAsync(new Workflow("test").WithParameter("environment", fromEnvironment: "LOOM_TEST_DEPLOY_ENV", defaultValue: "dev"));

            Assert.Equal("local", fromDefault);
            Assert.Equal("test-region", fromVariable);
        }
        finally
        {
            Environment.SetEnvironmentVariable("LOOM_TEST_DEPLOY_ENV", null);
        }
    }

    [Fact]
    public async Task SetAndVariablesFiles_WinOverTheEnvironmentsFile_WhichWinsOverTheWorkflowsDefaults()
    {
        Write("loom.staging.json", """{ "region": "from-environment-file", "replicas": 2 }""");
        Write("extra.json", """{ "replicas": 4 }""");
        var workflow = new Workflow("test").WithVariable("region", "from-workflow").WithVariable("replicas", "1");

        var (_, region, replicas, _) = await RunAsync(workflow, "--environment", "staging", "--variables", Path.Combine(_root, "extra.json"));
        var (_, setRegion, _, _) = await RunAsync(
            new Workflow("test").WithVariable("region", "from-workflow"), "--environment", "staging", "--set", "region=from-set");

        Assert.Equal("from-environment-file", region);
        Assert.Equal("4", replicas);
        Assert.Equal("from-set", setRegion);
    }

    [Fact]
    public async Task TheEnvironmentsFile_WinsOverUserSecrets()
    {
        Write("loom.staging.json", """{ "region": "from-environment-file" }""");
        Write("secrets.json", """{ "region": "from-user-secrets", "replicas": "9" }""");

        var (_, region, replicas, _) = await RunAsync(new Workflow("test").WithUserSecretsFile(Path.Combine(_root, "secrets.json")), "--environment", "staging");

        Assert.Equal("from-environment-file", region);
        Assert.Equal("9", replicas);
    }

    [Fact]
    public async Task NoFileForTheEnvironment_IsFine()
    {
        var (exitCode, region, _, logger) = await RunAsync(new Workflow("test"), "--environment", "staging");

        Assert.Equal(0, exitCode);
        Assert.Null(region);
        Assert.DoesNotContain(logger.Messages, m => m.Contains("environment from"));
    }

    [Fact]
    public async Task BothFiles_IsAnError()
    {
        Write("loom.staging.json", """{ "region": "a" }""");
        Write("loom.staging.env", "region=b");

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(1, (await RunAsync(new Workflow("test"), "--environment", "staging")).ExitCode));

        Assert.Contains("Both 'loom.staging.json' and 'loom.staging.env' are there for the 'staging' environment; keep one.", output);
    }

    [Fact]
    public async Task ABrokenFile_IsAnError()
    {
        Write("loom.staging.json", """{ "region": """);

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(1, (await RunAsync(new Workflow("test"), "--environment", "staging")).ExitCode));

        Assert.Contains("loom.staging.json", output);
    }

    [Theory]
    [InlineData("eu/west")]
    [InlineData("..")]
    [InlineData("$(region)-dev")]
    public async Task AnEnvironmentThatIsntAPlainName_LoadsNothing(string environment)
    {
        Write("loom...json", """{ "region": "wrong" }""");

        var (_, region, _, _) = await RunAsync(new Workflow("test").WithVariable("environment", environment).WithVariable("region", "unset"));

        Assert.Equal("unset", region);
    }

    [Fact]
    public async Task ADryRun_SaysWhichFileItRead()
    {
        Write("loom.staging.json", """{ "region": "eu-west-1" }""");

        var output = await ConsoleCapture.CaptureAsync(async () => await RunAsync(new Workflow("test"), "--environment", "staging", "--dry-run"));

        Assert.Contains("Variables for the 'staging' environment from loom.staging.json (1 variable(s))", output);
    }
}
