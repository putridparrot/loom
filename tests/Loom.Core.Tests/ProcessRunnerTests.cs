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
                "powershell",
                ["-NoProfile", "-Command", $"$PID | Out-File -FilePath '{pidFile}'; Start-Sleep -Seconds 30"],
                Directory.GetCurrentDirectory(),
                NullLogger.Instance,
                cts.Token);

            var startDeadline = DateTime.UtcNow.AddSeconds(10);
            while (!File.Exists(pidFile) && DateTime.UtcNow < startDeadline)
            {
                await Task.Delay(50);
            }

            Assert.True(File.Exists(pidFile), "child process did not report its PID in time");
            var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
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
