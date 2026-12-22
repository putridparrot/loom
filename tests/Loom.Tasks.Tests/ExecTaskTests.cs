using Loom.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class ExecTaskTests
{
    [Fact]
    public void VariablesSet_AreTheCaptureVariables_FromPropertiesOrInputs()
    {
        Assert.Empty(new ExecTask().VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(["out", "err", "code"], new ExecTask { CaptureStdoutAs = "out", CaptureStderrAs = "err", CaptureExitCodeAs = "code" }.VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(
            ["out", "err", "code"],
            new ExecTask().VariablesSet(new Dictionary<string, string> { ["captureStdoutAs"] = "out", ["captureStderrAs"] = "err", ["captureExitCodeAs"] = "code" }));
    }

    [Fact]
    public async Task ExecuteAsync_CapturesStderrSeparatelyFromStdout()
    {
        var task = new ExecTask
        {
            Command = ShellCommand,
            Arguments = Shell("echo to-out&& echo to-err 1>&2", "echo to-out; echo to-err 1>&2"),
            CaptureStdoutAs = "out",
            CaptureStderrAs = "err",
        };
        var context = NewStepContext(new Dictionary<string, string>());

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("to-out", context.Workflow.Variables["out"]);
        Assert.Equal("to-err", context.Workflow.Variables["err"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithLogOutputFalse_LogsNeitherStream_ButStillCaptures()
    {
        var logger = new ListLogger();
        var task = new ExecTask();
        var context = NewStepContext(
            new Dictionary<string, string>
            {
                ["command"] = ShellCommand,
                ["arguments"] = OperatingSystem.IsWindows() ? "/c \"echo quiet-out&& echo quiet-err 1>&2\"" : "-c \"echo quiet-out; echo quiet-err 1>&2\"",
                ["logOutput"] = "false",
                ["captureStdoutAs"] = "out",
            },
            logger);

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("quiet-out", context.Workflow.Variables["out"]);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("quiet-", StringComparison.Ordinal));
        Assert.Contains("Output is not logged (logOutput is false).", logger.Messages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_LogsStderrOnlyWhenItIsNotCapturedAsASecret(bool secret)
    {
        var logger = new ListLogger();
        var project = new LoomProject
        {
            Secrets = secret ? ["err"] : [],
            Steps =
            [
                new TaskStep
                {
                    Task = "exec",
                    Inputs = new()
                    {
                        ["command"] = ShellCommand,
                        ["arguments"] = OperatingSystem.IsWindows() ? "/c \"echo hidden-err 1>&2\"" : "-c \"echo hidden-err 1>&2\"",
                        ["captureStderrAs"] = "err",
                    },
                },
            ],
        };

        Assert.Equal(0, await Workflow.FromProject(project, new TaskRegistry([new ExecTask()])).RunAsync(new RunArguments(), logger));

        Assert.Equal(!secret, logger.Messages.Any(message => message.Contains("hidden-err", StringComparison.Ordinal)));
    }

    private static string ShellCommand => OperatingSystem.IsWindows() ? "cmd" : "sh";

    private static IReadOnlyList<InputString> Shell(string windows, string unix) =>
        OperatingSystem.IsWindows() ? ["/c", windows] : ["-c", unix];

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

    [Fact]
    public async Task ExecuteAsync_PassesStandardInput()
    {
        var task = new ExecTask
        {
            Command = OperatingSystem.IsWindows() ? "findstr" : "cat",
            Arguments = OperatingSystem.IsWindows() ? ["."] : [],
            StandardInput = "hello $(name)",
            CaptureStdoutAs = "echoed",
        };
        var context = NewStepContext(new Dictionary<string, string>());
        context.Workflow.Variables["name"] = "stdin";

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("hello stdin", context.Workflow.Variables["echoed"]);
    }

    [Fact]
    public async Task ExecuteAsync_AcceptsListedExitCodesAndCapturesTheCode()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["command"] = OperatingSystem.IsWindows() ? "cmd" : "sh",
            ["arguments"] = OperatingSystem.IsWindows() ? "/c exit 1" : "-c \"exit 1\"",
            ["successExitCodes"] = "0, 1",
            ["captureExitCodeAs"] = "diff_result",
        });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1", context.Workflow.Variables["diff_result"]);
    }

    [Fact]
    public async Task ExecuteAsync_CapturesZeroAsTheExitCode()
    {
        var task = new ExecTask
        {
            Command = OperatingSystem.IsWindows() ? "cmd" : "sh",
            Arguments = OperatingSystem.IsWindows() ? ["/c", "exit 0"] : ["-c", "exit 0"],
            CaptureExitCodeAs = "code",
        };
        var context = NewStepContext(new Dictionary<string, string>());

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("0", context.Workflow.Variables["code"]);
    }

    [Fact]
    public async Task ExecuteAsync_StillFailsOnAnUnlistedExitCode()
    {
        var task = new ExecTask
        {
            Command = OperatingSystem.IsWindows() ? "cmd" : "sh",
            Arguments = OperatingSystem.IsWindows() ? ["/c", "exit 2"] : ["-c", "exit 2"],
            SuccessExitCodes = [0, 1],
            CaptureExitCodeAs = "code",
        };
        var context = NewStepContext(new Dictionary<string, string>());

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
        Assert.False(context.Workflow.Variables.ContainsKey("code"));
    }

    [Fact]
    public async Task ExecuteAsync_RejectsAnExitCodeThatIsNotANumber()
    {
        var context = NewStepContext(new Dictionary<string, string> { ["command"] = "dotnet", ["successExitCodes"] = "0, one" });

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => new ExecTask().ExecuteAsync(context, CancellationToken.None));

        Assert.Contains("successExitCodes", ex.Message);
    }

    private sealed class ListLogger : ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        // Information and up, like the console without --verbose: the debug log repeats the command line.
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Messages.Enqueue(formatter(state, exception));
            }
        }
    }

    private static StepContext NewStepContext(IReadOnlyDictionary<string, string> inputs, ILogger? logger = null) => new()
    {
        Workflow = new WorkflowContext
        {
            WorkingDirectory = Directory.GetCurrentDirectory(),
            Logger = logger ?? NullLogger.Instance,
        },
        DisplayName = "exec",
        Inputs = inputs,
    };
}
