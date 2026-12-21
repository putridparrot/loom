using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>Optional settings for <see cref="ProcessRunner"/>.</summary>
public sealed record ProcessRunOptions
{
    /// <summary>When set, every stdout line is also appended to it, e.g. to turn command output into a workflow variable.</summary>
    public StringBuilder? CapturedOutput { get; init; }

    /// <summary>False to keep stdout out of the log, for a command that prints a secret. Stderr is always logged.</summary>
    public bool LogStandardOutput { get; init; } = true;

    /// <summary>Set for the process, on top of the ones Loom itself runs with.</summary>
    public IReadOnlyDictionary<string, string>? EnvironmentVariables { get; init; }
}

/// <summary>Runs an external process, streaming its output through the workflow logger, for tasks that shell out (dotnet build/test, git, etc.).</summary>
public static class ProcessRunner
{
    /// <summary>
    /// Runs a command for a step in the workflow's working directory (unless given another one),
    /// and fails the step if it exits non-zero, naming <paramref name="description"/> (e.g. "dotnet pack").
    /// </summary>
    public static async Task RunCheckedAsync(
        StepContext context,
        string description,
        string fileName,
        IEnumerable<string> arguments,
        ProcessRunOptions? options,
        CancellationToken cancellationToken,
        string? workingDirectory = null)
    {
        var exitCode = await RunAsync(
            fileName,
            arguments,
            workingDirectory ?? context.Workflow.WorkingDirectory,
            context.Workflow.Logger,
            options ?? new ProcessRunOptions(),
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{description}' exited with code {exitCode}.");
        }
    }

    /// <param name="capturedOutput">When given, every stdout line is also appended to it (in addition to being logged) - e.g. so a caller can turn command output into a workflow variable.</param>
    public static Task<int> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        ILogger logger,
        CancellationToken cancellationToken,
        StringBuilder? capturedOutput = null) =>
        RunAsync(fileName, arguments, workingDirectory, logger, new ProcessRunOptions { CapturedOutput = capturedOutput }, cancellationToken);

    /// <summary>Runs a process and returns its exit code.</summary>
    public static async Task<int> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        ILogger logger,
        ProcessRunOptions options,
        CancellationToken cancellationToken)
    {
        var capturedOutput = options.CapturedOutput;
        var logStandardOutput = options.LogStandardOutput;
        var argumentList = arguments.ToList();
        var startInfo = NewStartInfo(fileName, workingDirectory, options);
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

            process.StartInfo = NewStartInfo(WindowsBatchCommand.Shell, workingDirectory, options);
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

    private static ProcessStartInfo NewStartInfo(string fileName, string workingDirectory, ProcessRunOptions options)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var (key, value) in options.EnvironmentVariables ?? new Dictionary<string, string>())
        {
            startInfo.Environment[key] = value;
        }

        return startInfo;
    }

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
