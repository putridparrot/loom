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
                    ? ["-NoProfile", "-Command", $"$PID | Out-File -FilePath '{pidFile}'; Start-Sleep -Seconds 30"]
                    : ["-c", $"echo $$ > '{pidFile}'; sleep 30"],
                Directory.GetCurrentDirectory(),
                NullLogger.Instance,
                cts.Token);

            var startDeadline = DateTime.UtcNow.AddSeconds(10);
            int pid;
            while (!TryReadPid(pidFile, out pid) && DateTime.UtcNow < startDeadline)
            {
                await Task.Delay(50);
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
