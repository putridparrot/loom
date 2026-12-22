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
[TaskDescription("Runs any external program: the escape hatch for tools without a task of their own, such as helm, kubectl, az or a deploy script.")]
public sealed class ExecTask : ITask, ISetsVariables
{
    public string Name => "exec";

    /// <summary>The program to run. Required.</summary>
    [TaskInput(Required = true, Description = "The program to run.")]
    public InputString Command { get; init; }

    /// <summary>
    /// One item per argument, passed as is. As a string input instead, it's split the way a shell
    /// would (a double-quoted segment stays one argument) before <c>$(name)</c> tokens are expanded.
    /// </summary>
    [TaskInput(Description = "The arguments, one item each and passed as is. A single string is split the way a shell would, keeping a double-quoted segment as one argument.")]
    public IReadOnlyList<InputString>? Arguments { get; init; }

    /// <summary>Relative to the workflow's working directory. Defaults to it.</summary>
    [TaskInput(Description = "Where to run the program, relative to the working directory. Defaults to the working directory.")]
    public InputString WorkingDirectory { get; init; }

    /// <summary>A variable to store the trimmed standard output in. If it's a secret, the output isn't logged.</summary>
    [TaskInput(Description = "A variable to store the trimmed standard output in. If it is a secret, the output isn't logged.")]
    public InputString CaptureStdoutAs { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for the command.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for the program.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    /// <summary>
    /// Text written to the command's standard input. <c>$(name)</c> is expanded, so this is how to
    /// hand a command a secret it reads from stdin without putting it on the command line. Without
    /// it, the command gets no input: a prompt sees end-of-input rather than waiting.
    /// </summary>
    [TaskInput(Description = "Text written to the program's standard input, e.g. a secret it reads from stdin. Without it, the program gets no input.")]
    public InputString StandardInput { get; init; }

    /// <summary>Exit codes that count as success. Defaults to 0 alone. E.g. <c>[0, 1]</c> for a tool that exits 1 for "changes found".</summary>
    [TaskInput(Description = "Exit codes that count as success. Defaults to 0 alone.")]
    public IReadOnlyList<int>? SuccessExitCodes { get; init; }

    /// <summary>A variable to store the exit code in, for later steps or conditions; useful with <see cref="SuccessExitCodes"/>.</summary>
    [TaskInput(Description = "A variable to store the exit code in, for later steps or conditions.")]
    public InputString CaptureExitCodeAs { get; init; }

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

        var captureExitCodeAs = options.GetOptional("captureExitCodeAs", CaptureExitCodeAs);

        var exitCode = await ProcessRunner.RunCheckedAsync(
            context,
            command,
            command,
            arguments,
            new ProcessRunOptions
            {
                CapturedOutput = capturedOutput,
                LogStandardOutput = !capturesSecret,
                EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables),
                StandardInput = options.GetOptional("standardInput", StandardInput),
                SuccessExitCodes = options.GetIntList("successExitCodes", SuccessExitCodes),
            },
            cancellationToken,
            workingDirectory).ConfigureAwait(false);

        if (captureStdoutAs is not null)
        {
            context.Workflow.Variables[captureStdoutAs] = capturedOutput!.ToString().Trim();
        }

        if (captureExitCodeAs is not null)
        {
            context.Workflow.Variables[captureExitCodeAs] = exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The variables named by <c>captureStdoutAs</c> and <c>captureExitCodeAs</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        foreach (var (property, name) in new[] { (CaptureStdoutAs, "captureStdoutAs"), (CaptureExitCodeAs, "captureExitCodeAs") })
        {
            var variable = property.IsSet ? property.Template : inputs.GetValueOrDefault(name);
            if (!string.IsNullOrWhiteSpace(variable))
            {
                yield return variable;
            }
        }
    }

    internal IReadOnlyList<string> ResolveArguments(StepContext context) => ResolveArguments(Options(context));

    private IReadOnlyList<string> ResolveArguments(TaskOptions options) =>
        options.GetList("arguments", Arguments, CommandLineTokenizer.Split);

    private static TaskOptions Options(StepContext context) =>
        new(context, "command", "arguments", "workingDirectory", "captureStdoutAs", "environmentVariables", "standardInput", "successExitCodes", "captureExitCodeAs");
}
