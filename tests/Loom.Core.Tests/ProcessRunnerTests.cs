using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

public class ProcessRunnerTests
{
    [Fact]
    public async Task RunAsync_KillsTheChildProcessWhenCancelled()
    {
        var pidFile = Path.Combine(Path.GetTempPath(), $"loom-test-pid-{Guid.NewGuid()}.txt");
        try
        {
            using var cts = new CancellationTokenSource();

            var runTask = ProcessRunner.RunAsync(
                OperatingSystem.IsWindows() ? "powershell" : "sh",
                OperatingSystem.IsWindows()
                    ? ["-NoProfile", "-Command", $"$PID | Out-File -FilePath '{pidFile}'; Start-Sleep -Seconds 120"]
                    : ["-c", $"echo $$ > '{pidFile}'; sleep 120"],
                Directory.GetCurrentDirectory(),
                NullLogger.Instance,
                cts.Token);

            // Windows PowerShell can take well over 10 seconds to start on a busy CI agent. The wait
            // ends as soon as the PID is there, so a generous limit costs nothing when it's quick;
            // the child sleeps far longer than this, so it's still running when it's cancelled.
            var startDeadline = DateTime.UtcNow.AddSeconds(60);
            int pid;
            while (!TryReadPid(pidFile, out pid) && DateTime.UtcNow < startDeadline && !runTask.IsCompleted)
            {
                await Task.Delay(50);
            }

            // A child that exited early (e.g. failed to start) shows its own error rather than a timeout.
            if (runTask.IsCompleted && pid <= 0)
            {
                await runTask;
            }

            Assert.True(pid > 0, "child process did not report its PID in time");
            Assert.True(IsProcessRunning(pid), "child process should be running before cancellation");

            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);

            var killedDeadline = DateTime.UtcNow.AddSeconds(5);
            while (IsProcessRunning(pid) && DateTime.UtcNow < killedDeadline)
            {
                await Task.Delay(50);
            }

            Assert.False(IsProcessRunning(pid), $"process {pid} should have been killed after cancellation, but is still running");
        }
        finally
        {
            File.Delete(pidFile);
        }
    }

    [Fact]
    public async Task RunAsync_SetsEnvironmentVariablesAndCapturesOutput()
    {
        var output = new System.Text.StringBuilder();
        var options = new ProcessRunOptions
        {
            CapturedOutput = output,
            EnvironmentVariables = new Dictionary<string, string> { ["LOOM_TEST_VALUE"] = "from-loom" },
        };

        var (shell, arguments) = Shell("echo %LOOM_TEST_VALUE%", "echo $LOOM_TEST_VALUE");
        Assert.Equal(0, await ProcessRunner.RunAsync(shell, arguments, Directory.GetCurrentDirectory(), NullLogger.Instance, options, CancellationToken.None));
        Assert.Equal("from-loom", output.ToString().Trim());
    }

    [Fact]
    public async Task RunCheckedAsync_FailsTheStepOnANonZeroExit()
    {
        var context = new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
            DisplayName = "Fails",
            Inputs = new Dictionary<string, string>(),
        };

        var (shell, arguments) = Shell("exit 3", "exit 3");
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            ProcessRunner.RunCheckedAsync(context, "shell exit", shell, arguments, null, CancellationToken.None));

        Assert.Equal("Step 'Fails': 'shell exit' exited with code 3.", ex.Message);
    }

    [Fact]
    public async Task RunAsync_WritesStandardInputToTheProcess()
    {
        var output = new System.Text.StringBuilder();
        var options = new ProcessRunOptions { CapturedOutput = output, StandardInput = "from stdin\n" };

        // findstr with "." prints every non-empty line it reads; cat prints everything.
        var (command, arguments) = OperatingSystem.IsWindows() ? ("findstr", new[] { "." }) : ("cat", Array.Empty<string>());
        Assert.Equal(0, await ProcessRunner.RunAsync(command, arguments, Directory.GetCurrentDirectory(), NullLogger.Instance, options, CancellationToken.None));
        Assert.Equal("from stdin", output.ToString().Trim());
    }

    [Fact]
    public async Task RunAsync_ClosesStandardInputSoAReaderDoesNotWait()
    {
        // Without input the child gets end-of-input at once, rather than the console's stdin.
        var (command, arguments) = OperatingSystem.IsWindows() ? ("findstr", new[] { "." }) : ("cat", Array.Empty<string>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await ProcessRunner.RunAsync(command, arguments, Directory.GetCurrentDirectory(), NullLogger.Instance, new ProcessRunOptions(), timeout.Token);
    }

    [Fact]
    public async Task RunCheckedAsync_ReturnsAnExitCodeListedAsSuccess()
    {
        var context = new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
            DisplayName = "Allowed",
            Inputs = new Dictionary<string, string>(),
        };

        var (shell, arguments) = Shell("exit 3", "exit 3");
        var options = new ProcessRunOptions { SuccessExitCodes = [0, 3] };

        Assert.Equal(3, await ProcessRunner.RunCheckedAsync(context, "shell exit", shell, arguments, options, CancellationToken.None));
    }

    [Fact]
    public async Task RunCheckedAsync_FailsOnZeroWhenZeroIsNotListed()
    {
        var context = new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
            DisplayName = "Only one",
            Inputs = new Dictionary<string, string>(),
        };

        var (shell, arguments) = Shell("exit 0", "exit 0");
        var options = new ProcessRunOptions { SuccessExitCodes = [1] };

        await Assert.ThrowsAsync<LoomTaskException>(() =>
            ProcessRunner.RunCheckedAsync(context, "shell exit", shell, arguments, options, CancellationToken.None));
    }

    [Theory]
    [InlineData(false, Microsoft.Extensions.Logging.LogLevel.Warning)]
    [InlineData(true, Microsoft.Extensions.Logging.LogLevel.Information)]
    public async Task RunAsync_LogsStandardErrorAtTheChosenLevel(bool progress, Microsoft.Extensions.Logging.LogLevel expected)
    {
        var logger = new LevelLogger();
        var (shell, arguments) = Shell("echo progress 1>&2", "echo progress 1>&2");

        await ProcessRunner.RunAsync(shell, arguments, Directory.GetCurrentDirectory(), logger, new ProcessRunOptions { StandardErrorIsProgress = progress }, CancellationToken.None);

        Assert.Contains((expected, "progress"), logger.Lines.Select(line => (line.Level, line.Text.Trim())));
    }

    private sealed class LevelLogger : Microsoft.Extensions.Logging.ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<(Microsoft.Extensions.Logging.LogLevel Level, string Text)> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue((logLevel, formatter(state, exception)));
    }

    /// <summary>Runs a one-line script with cmd on Windows and sh elsewhere.</summary>
    private static (string FileName, string[] Arguments) Shell(string windowsScript, string unixScript) =>
        OperatingSystem.IsWindows() ? ("cmd", ["/c", windowsScript]) : ("sh", ["-c", unixScript]);

    // The file exists before the child has finished writing (and closed) it.
    private static bool TryReadPid(string path, out int pid)
    {
        pid = 0;
        try
        {
            return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out pid);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool IsProcessRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
