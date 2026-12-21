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

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var command = context.GetRequiredInput("command");
        var arguments = ResolveArguments(context);

        var workingDirectory = context.GetInputOrDefault("workingDirectory") is { } relative
            ? Path.Combine(context.Workflow.WorkingDirectory, relative)
            : context.Workflow.WorkingDirectory;

        var captureStdoutAs = context.GetInputOrDefault("captureStdoutAs");
        var capturedOutput = captureStdoutAs is not null ? new StringBuilder() : null;

        // The value can't be redacted until it has been captured, so don't log it on the way.
        var capturesSecret = captureStdoutAs is not null && context.Workflow.IsSecret(captureStdoutAs);
        if (capturesSecret)
        {
            context.Workflow.Logger.LogInformation("Output is not logged: it is captured as the secret '{Variable}'.", captureStdoutAs);
        }

        var exitCode = await ProcessRunner.RunAsync(
            command,
            arguments,
            workingDirectory,
            context.Workflow.Logger,
            cancellationToken,
            capturedOutput,
            logStandardOutput: !capturesSecret).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{command}' exited with code {exitCode}.");
        }

        if (captureStdoutAs is not null)
        {
            context.Workflow.Variables[captureStdoutAs] = capturedOutput!.ToString().Trim();
        }
    }

    /// <summary>
    /// Splits the arguments as written and only then substitutes variables, so a value containing
    /// spaces or quotes stays part of one argument instead of being re-split.
    /// </summary>
    internal static IReadOnlyList<string> ResolveArguments(StepContext context) =>
        context.RawInputs.TryGetValue("arguments", out var raw)
            ? CommandLineTokenizer.Split(raw).Select(argument => VariableExpander.Expand(argument, context.Workflow.Variables)).ToList()
            : CommandLineTokenizer.Split(context.GetInput("arguments", string.Empty));
}
