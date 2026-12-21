using Loom.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class ExecTaskTests
{
    [Fact]
    public async Task ExecuteAsync_RunsTheGivenCommandSuccessfully()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["command"] = "dotnet",
            ["arguments"] = "--version",
        });

        await task.ExecuteAsync(context, CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsALoomTaskExceptionWhenTheCommandExitsNonZero()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["command"] = "dotnet",
            ["arguments"] = "nonexistent-verb-xyz",
        });

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenCommandInputIsMissing()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>());

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_CapturesStdoutIntoAWorkflowVariableWhenRequested()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            // A string of arguments, split like a shell would.
            ["command"] = OperatingSystem.IsWindows() ? "cmd" : "sh",
            ["arguments"] = OperatingSystem.IsWindows() ? "/c echo hello-world" : "-c \"echo hello-world\"",
            ["captureStdoutAs"] = "greeting",
        });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("hello-world", context.Workflow.Variables["greeting"]);
    }

    [Fact]
    public async Task ExecuteAsync_SetsEnvironmentVariables()
    {
        var task = new ExecTask
        {
            Command = OperatingSystem.IsWindows() ? "cmd" : "sh",
            Arguments = OperatingSystem.IsWindows() ? ["/c", "echo %LOOM_GREETING%"] : ["-c", "echo \"$LOOM_GREETING\""],
            CaptureStdoutAs = "greeting",
            EnvironmentVariables = ["LOOM_GREETING=hello $(name)"],
        };
        var context = NewStepContext(new Dictionary<string, string>());
        context.Workflow.Variables["name"] = "world";

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("hello world", context.Workflow.Variables["greeting"]);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotSetAnyVariableWhenCaptureStdoutAsIsNotGiven()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["command"] = "dotnet",
            ["arguments"] = "--version",
        });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Empty(context.Workflow.Variables);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_LogsCapturedOutputOnlyWhenItIsNotASecret(bool secret)
    {
        var logger = new ListLogger();
        var project = new LoomProject
        {
            Secrets = secret ? ["sdk"] : [],
            Steps =
            [
                new TaskStep
                {
                    Task = "exec",
                    Inputs = new() { ["command"] = "dotnet", ["arguments"] = "--version", ["captureStdoutAs"] = "sdk" },
                },
            ],
        };
        project.Steps.Add(new TaskStep { Task = "exec", DisplayName = "Captured $(sdk)", Inputs = new() { ["command"] = "dotnet", ["arguments"] = "--version" } });

        Assert.Equal(0, await Workflow.FromProject(project, new TaskRegistry([new ExecTask()])).RunAsync(new RunArguments(), logger));

        // The second step's display name shows the captured value, unless it is a secret.
        var captured = logger.Messages.Single(m => m.StartsWith("==> Captured ", StringComparison.Ordinal))["==> Captured ".Length..];
        Assert.Equal(secret, captured == "***");
        Assert.Equal(!secret, logger.Messages.Count(m => m == captured) == 2);
    }

    private sealed class ListLogger : ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Enqueue(formatter(state, exception));
    }

    private static StepContext NewStepContext(IReadOnlyDictionary<string, string> inputs) => new()
    {
        Workflow = new WorkflowContext
        {
            WorkingDirectory = Directory.GetCurrentDirectory(),
            Logger = NullLogger.Instance,
        },
        DisplayName = "exec",
        Inputs = inputs,
    };
}
