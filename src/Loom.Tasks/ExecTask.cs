using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Runs an arbitrary external program - the escape hatch for tools that don't have a
/// dedicated <see cref="ITask"/> yet (helm, kubectl, az, a deploy script, ...). Reach for a
/// purpose-built task once a given invocation is common enough to be worth its own inputs
/// and error handling; until then, <c>exec</c> covers it.
/// </summary>
public sealed class ExecTask : ITask
{
    public string Name => "exec";

    /// <summary>The program to run. Required.</summary>
    public InputString Command { get; init; }

    /// <summary>
    /// One item per argument, passed as is. As a string input instead, it's split the way a shell
    /// would (a double-quoted segment stays one argument) before <c>$(name)</c> tokens are expanded.
    /// </summary>
    public IReadOnlyList<InputString>? Arguments { get; init; }

    /// <summary>Relative to the workflow's working directory. Defaults to it.</summary>
    public InputString WorkingDirectory { get; init; }

    /// <summary>A variable to store the trimmed standard output in. If it's a secret, the output isn't logged.</summary>
    public InputString CaptureStdoutAs { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for the command.</summary>
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = Options(context);
        var command = options.GetRequired("command", Command);
        var arguments = ResolveArguments(options);

        var workingDirectory = options.GetOptional("workingDirectory", WorkingDirectory) is { } relative
            ? Path.Combine(context.Workflow.WorkingDirectory, relative)
            : context.Workflow.WorkingDirectory;

        var captureStdoutAs = options.GetOptional("captureStdoutAs", CaptureStdoutAs);
        var capturedOutput = captureStdoutAs is not null ? new StringBuilder() : null;

        // The value can't be redacted until it has been captured, so don't log it on the way.
        var capturesSecret = captureStdoutAs is not null && context.Workflow.IsSecret(captureStdoutAs);
        if (capturesSecret)
        {
            context.Workflow.Logger.LogInformation("Output is not logged: it is captured as the secret '{Variable}'.", captureStdoutAs);
        }

        await ProcessRunner.RunCheckedAsync(
            context,
            command,
            command,
            arguments,
            new ProcessRunOptions
            {
                CapturedOutput = capturedOutput,
                LogStandardOutput = !capturesSecret,
                EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables),
            },
            cancellationToken,
            workingDirectory).ConfigureAwait(false);

        if (captureStdoutAs is not null)
        {
            context.Workflow.Variables[captureStdoutAs] = capturedOutput!.ToString().Trim();
        }
    }

    internal IReadOnlyList<string> ResolveArguments(StepContext context) => ResolveArguments(Options(context));

    private IReadOnlyList<string> ResolveArguments(TaskOptions options) =>
        options.GetList("arguments", Arguments, CommandLineTokenizer.Split);

    private static TaskOptions Options(StepContext context) =>
        new(context, "command", "arguments", "workingDirectory", "captureStdoutAs", "environmentVariables");
}
