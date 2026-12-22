using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>A process a task wants to run: the program, its arguments, where to run it and how.</summary>
/// <param name="FileName">The program, e.g. <c>dotnet</c> or <c>git</c>.</param>
/// <param name="Arguments">Each argument on its own; they are passed as they are, with no shell in between.</param>
/// <param name="WorkingDirectory">The folder the process runs in.</param>
/// <param name="Options">Output capture, logging, environment variables, standard input and success codes.</param>
public sealed record ProcessRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    ProcessRunOptions Options);

/// <summary>
/// Starts the processes tasks run. The workflow's <see cref="WorkflowContext.Processes"/> holds the
/// one in use: <see cref="SystemProcessRunner"/> unless a test swaps in a fake that records each
/// <see cref="ProcessRequest"/> and returns scripted output and exit codes instead.
/// </summary>
public interface IProcessRunner
{
    /// <summary>
    /// Runs the process and returns its exit code. Output lines go to <paramref name="logger"/> and to
    /// <see cref="ProcessRunOptions.CapturedOutput"/> and <see cref="ProcessRunOptions.CapturedError"/>
    /// as the options say. Cancelling stops the process.
    /// </summary>
    Task<int> RunAsync(ProcessRequest request, ILogger logger, CancellationToken cancellationToken);
}

/// <summary>Starts real processes, as <see cref="ProcessRunner.RunAsync(string, IEnumerable{string}, string, ILogger, ProcessRunOptions, CancellationToken)"/> does. The default.</summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    /// <summary>The one instance; it holds no state.</summary>
    public static SystemProcessRunner Instance { get; } = new();

    private SystemProcessRunner()
    {
    }

    /// <inheritdoc />
    public Task<int> RunAsync(ProcessRequest request, ILogger logger, CancellationToken cancellationToken) =>
        ProcessRunner.RunAsync(request.FileName, request.Arguments, request.WorkingDirectory, logger, request.Options, cancellationToken);
}
