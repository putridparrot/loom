using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>Runs an external process, streaming its output through the workflow logger, for tasks that shell out (dotnet build/test, git, etc.).</summary>
public static class ProcessRunner
{
    /// <param name="capturedOutput">When given, every stdout line is also appended to it (in addition to being logged) - e.g. so a caller can turn command output into a workflow variable.</param>
    public static Task<int> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        ILogger logger,
        CancellationToken cancellationToken,
        StringBuilder? capturedOutput = null) =>
        RunAsync(fileName, arguments, workingDirectory, logger, cancellationToken, capturedOutput, logStandardOutput: true);

    /// <param name="capturedOutput">When given, every stdout line is also appended to it.</param>
    /// <param name="logStandardOutput">False to keep stdout out of the log, for a command that prints a secret. Stderr is always logged.</param>
    public static async Task<int> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        ILogger logger,
        CancellationToken cancellationToken,
        StringBuilder? capturedOutput,
        bool logStandardOutput)
    {
        var argumentList = arguments.ToList();
        var startInfo = NewStartInfo(fileName, workingDirectory);
        foreach (var argument in argumentList)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                if (logStandardOutput)
                {
                    logger.LogInformation("{Line}", e.Data);
                }

                capturedOutput?.AppendLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                logger.LogWarning("{Line}", e.Data);
            }
        };

        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            // Windows only finds bare names ending in .exe, but many tools (npm, az, ...) are batch files.
            if (WindowsBatchCommand.Find(fileName) is not { } batchPath)
            {
                throw new LoomTaskException($"Could not start '{fileName}': {ex.Message}", ex);
            }

            process.StartInfo = NewStartInfo(WindowsBatchCommand.Shell, workingDirectory);
            process.StartInfo.Arguments = WindowsBatchCommand.BuildShellArguments(batchPath, argumentList);
            try
            {
                process.Start();
            }
            catch (Win32Exception batchEx)
            {
                throw new LoomTaskException($"Could not start '{batchPath}': {batchEx.Message}", batchEx);
            }
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelling the token only stops us waiting - the process itself keeps running
            // unless we kill it ourselves (fail-fast abort, a step timeout, or Ctrl+C).
            TryKill(process, logger);
            throw;
        }

        return process.ExitCode;
    }

    private static ProcessStartInfo NewStartInfo(string fileName, string workingDirectory) => new(fileName)
    {
        WorkingDirectory = workingDirectory,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };

    private static void TryKill(Process process, ILogger logger)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Failed to terminate cancelled process '{FileName}': {Message}", process.StartInfo.FileName, ex.Message);
        }
    }
}
