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
