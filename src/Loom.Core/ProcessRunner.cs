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

    /// <summary>False to keep stdout out of the log, for a command that prints a secret.</summary>
    public bool LogStandardOutput { get; init; } = true;

    /// <summary>What the program writes stdout and stderr in, e.g. UTF-8 for git. Defaults to the console's encoding.</summary>
    public Encoding? OutputEncoding { get; init; }

    /// <summary>When set, every stderr line is also appended to it.</summary>
    public StringBuilder? CapturedError { get; init; }

    /// <summary>False to keep stderr out of the log, for a command that prints a secret or a lot of noise there.</summary>
    public bool LogStandardError { get; init; } = true;

    /// <summary>
    /// Log stderr lines as information instead of warnings, for a tool that writes its normal
    /// progress there, such as <c>docker build</c> and <c>docker compose</c>.
    /// </summary>
    public bool StandardErrorIsProgress { get; init; }

    /// <summary>Set for the process, on top of the ones Loom itself runs with.</summary>
    public IReadOnlyDictionary<string, string>? EnvironmentVariables { get; init; }

    /// <summary>
    /// Written to the process's standard input, which is then closed. The safe way to hand a
    /// program a secret it can read from stdin (<c>docker login --password-stdin</c>), since a
    /// command line can be seen by other processes. When null, the process gets no input at all,
    /// so a program that prompts sees end-of-input instead of waiting forever.
    /// </summary>
    public string? StandardInput { get; init; }

    /// <summary>Exit codes <see cref="ProcessRunner.RunCheckedAsync"/> treats as success. Defaults to 0 alone.</summary>
    public IReadOnlyCollection<int>? SuccessExitCodes { get; init; }
}

/// <summary>
/// Runs an external process, streaming its output through the workflow logger, for tasks that shell
/// out (dotnet build/test, git, etc.). The overloads that take a <see cref="StepContext"/> go through
/// <see cref="WorkflowContext.Processes"/>, so a test can replace them; the others always start a real process.
/// </summary>
public static class ProcessRunner
{
    /// <summary>
    /// Runs a command for a step in the workflow's working directory (unless given another one),
    /// and fails the step if it exits with a code other than 0 (or one of
    /// <see cref="ProcessRunOptions.SuccessExitCodes"/>), naming <paramref name="description"/>
    /// (e.g. "dotnet pack"). Returns the exit code.
    /// </summary>
    public static async Task<int> RunCheckedAsync(
        StepContext context,
        string description,
        string fileName,
        IEnumerable<string> arguments,
        ProcessRunOptions? options,
        CancellationToken cancellationToken,
        string? workingDirectory = null)
    {
        options ??= new ProcessRunOptions();
        var exitCode = await RunAsync(context, fileName, arguments, options, cancellationToken, workingDirectory).ConfigureAwait(false);

        var success = options.SuccessExitCodes is { Count: > 0 } codes ? codes.Contains(exitCode) : exitCode == 0;
        if (!success)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{description}' exited with code {exitCode}.");
        }

        return exitCode;
    }

    /// <summary>
    /// Runs a command for a step in the workflow's working directory (unless given another one)
    /// through <see cref="WorkflowContext.Processes"/>, and returns its exit code without checking
    /// it, for a task that decides itself what an exit code means.
    /// </summary>
    public static Task<int> RunAsync(
        StepContext context,
        string fileName,
        IEnumerable<string> arguments,
        ProcessRunOptions? options,
        CancellationToken cancellationToken,
        string? workingDirectory = null) =>
        context.Workflow.Processes.RunAsync(
            new ProcessRequest(fileName, arguments.ToList(), workingDirectory ?? context.Workflow.WorkingDirectory, options ?? new ProcessRunOptions()),
            context.Workflow.Logger,
            cancellationToken);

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
        var capturedError = options.CapturedError;
        var logStandardError = options.LogStandardError;
        var errorLevel = options.StandardErrorIsProgress ? LogLevel.Information : LogLevel.Warning;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                if (logStandardError)
                {
                    logger.Log(errorLevel, "{Line}", e.Data);
                }

                capturedError?.AppendLine(e.Data);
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

        var clock = Stopwatch.StartNew();
        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug("Running: {Command} (in {WorkingDirectory})", DescribeCommand(fileName, argumentList), workingDirectory);
            if (options.EnvironmentVariables is { Count: > 0 } environment)
            {
                logger.LogDebug("With environment variables: {Names}", string.Join(", ", environment.Keys.Order(StringComparer.Ordinal)));
            }
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // Closing stdin, with or without input, is what tells a program reading it that there's no more.
        try
        {
            if (options.StandardInput is { } input)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The program exited without reading its input; its exit code says what happened.
        }
        catch (OperationCanceledException)
        {
            TryKill(process, logger);
            throw;
        }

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

        logger.LogDebug("{FileName} exited with code {ExitCode} after {Seconds:0.0}s.", fileName, process.ExitCode, clock.Elapsed.TotalSeconds);
        return process.ExitCode;
    }

    /// <summary>The command as it could be typed, quoting an argument that is empty or has spaces or quotes, for the debug log.</summary>
    internal static string DescribeCommand(string fileName, IEnumerable<string> arguments) =>
        string.Join(' ', arguments.Prepend(fileName).Select(argument =>
            argument.Length == 0 || argument.Any(char.IsWhiteSpace) || argument.Contains('"')
                ? "\"" + argument.Replace("\"", "\\\"") + "\""
                : argument));

    private static ProcessStartInfo NewStartInfo(string fileName, string workingDirectory, ProcessRunOptions options)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = options.OutputEncoding,
            StandardErrorEncoding = options.OutputEncoding,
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
