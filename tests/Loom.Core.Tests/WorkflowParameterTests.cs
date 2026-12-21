namespace Loom.Core.Tests;

public class WorkflowParameterTests
{
    [Fact]
    public async Task Parameter_IsSetWithSet()
    {
        string? seen = null;
        var workflow = new Workflow("test")
            .WithParameter("version")
            .Step("use $(version)", context => seen = context.DisplayName);

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--set", "version=1.2.3"]), new CapturingLogger()));
        Assert.Equal("use 1.2.3", seen);
    }

    [Fact]
    public async Task MissingParameters_AreAllReportedBeforeAnythingRuns()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .WithParameter("version", "The package version")
            .WithParameter("api_key", fromEnvironment: "LOOM_TEST_UNSET_VARIABLE_1", secret: true)
            .WithParameter("configuration", defaultValue: "Release")
            .Step("build", _ => ran = true);

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger())));

        Assert.False(ran);
        Assert.Contains("Missing required parameters", output);
        Assert.Contains("version - The package version", output);
        Assert.Contains("api_key (or set the environment variable LOOM_TEST_UNSET_VARIABLE_1)", output);
        Assert.DoesNotContain("configuration", output);
    }

    [Fact]
    public async Task MissingParameters_FailADryRunToo()
    {
        var workflow = new Workflow("test").WithParameter("version").Step("build", _ => { });

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(1, await workflow.RunAsync(["--dry-run"])));

        Assert.Contains("version", output);
        Assert.DoesNotContain("Dry run", output);
    }

    [Fact]
    public async Task Parameter_IsReadFromTheEnvironment_AndSetWins()
    {
        const string name = "LOOM_TEST_PARAMETER_FROM_ENVIRONMENT";
        Environment.SetEnvironmentVariable(name, "from-environment");
        try
        {
            string? seen = null;
            var workflow = new Workflow("test")
                .WithParameter("token", fromEnvironment: name, defaultValue: "from-default")
                .Step("use", context => seen = context.Workflow.Variables["token"]);

            Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
            Assert.Equal("from-environment", seen);

            Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--set", "token=from-set"]), new CapturingLogger()));
            Assert.Equal("from-set", seen);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task Parameter_FallsBackToItsDefault()
    {
        string? seen = null;
        var workflow = new Workflow("test")
            .WithParameter("configuration", fromEnvironment: "LOOM_TEST_UNSET_VARIABLE_2", defaultValue: "Release")
            .Step("use", context => seen = context.Workflow.Variables["configuration"]);

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal("Release", seen);
    }

    [Fact]
    public async Task SecretParameter_IsRedacted()
    {
        const string name = "LOOM_TEST_SECRET_PARAMETER";
        Environment.SetEnvironmentVariable(name, "hunter2-secret");
        try
        {
            var logger = new CapturingLogger();
            var workflow = new Workflow("test")
                .WithParameter("password", fromEnvironment: name, secret: true)
                .Step("log", context => context.Workflow.Logger.LogInformationMessage($"password is {context.Workflow.Variables["password"]}"));

            Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));
            Assert.Contains(logger.Messages, m => m.Contains("password is ***"));
            Assert.DoesNotContain(logger.Messages, m => m.Contains("hunter2-secret"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void Parameter_CannotShareANameWithAVariableOrAnotherParameter()
    {
        Assert.Contains("already a variable", Assert.Throws<LoomException>(() => new Workflow("test").WithVariable("x", "1").WithParameter("X")).Message);
        Assert.Contains("already a parameter", Assert.Throws<LoomException>(() => new Workflow("test").WithParameter("x").WithVariable("X", "1")).Message);
        Assert.Contains("already a parameter", Assert.Throws<LoomException>(() => new Workflow("test").WithParameter("x").WithParameter("x")).Message);
    }
}

internal static class LoggerTestExtensions
{
    public static void LogInformationMessage(this Microsoft.Extensions.Logging.ILogger logger, string message) =>
        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger, "{Message}", message);
}
