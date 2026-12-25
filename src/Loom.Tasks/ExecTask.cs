using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Runs an arbitrary external program - the escape hatch for tools that don't have a
/// dedicated <see cref="ITask"/> yet (helm, kubectl, az, a deploy script, ...). Reach for a
/// purpose-built task once a given invocation is common enough to be worth its own inputs
/// and error handling; until then, <c>exec</c> covers it. Sets only the variables named in
/// <see cref="CaptureStdoutAs"/>, <see cref="CaptureStderrAs"/> and <see cref="CaptureExitCodeAs"/>.
/// </summary>
[TaskDescription("Runs any external program: the escape hatch for tools without a task of their own, such as helm, kubectl, az or a deploy script.")]
public sealed class ExecTask : ITask, ISetsVariables, IRunsPrograms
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

    /// <summary>A variable to store the trimmed standard error in. If it's a secret, standard error isn't logged.</summary>
    [TaskInput(Description = "A variable to store the trimmed standard error in. If it is a secret, standard error isn't logged.")]
    public InputString CaptureStderrAs { get; init; }

    /// <summary>
    /// False keeps the program's output, standard output and standard error alike, out of the log;
    /// it can still be captured. For a tool that prints something sensitive or a lot of noise.
    /// </summary>
    [TaskInput(Description = "Log the program's output. Defaults to true; false keeps standard output and standard error out of the log, though they can still be captured.")]
    public bool? LogOutput { get; init; }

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
        var captureStderrAs = options.GetOptional("captureStderrAs", CaptureStderrAs);
        var capturedError = captureStderrAs is not null ? new StringBuilder() : null;

        // A value can't be redacted until it has been captured, so don't log it on the way.
        var logOutput = options.GetBool("logOutput", LogOutput, defaultValue: true);
        var logStandardOutput = logOutput && !IsSecret(captureStdoutAs);
        var logStandardError = logOutput && !IsSecret(captureStderrAs);
        if (!logOutput)
        {
            context.Workflow.Logger.LogInformation("Output is not logged (logOutput is false).");
        }
        else
        {
            if (!logStandardOutput)
            {
                context.Workflow.Logger.LogInformation("Output is not logged: it is captured as the secret '{Variable}'.", captureStdoutAs);
            }

            if (!logStandardError)
            {
                context.Workflow.Logger.LogInformation("Standard error is not logged: it is captured as the secret '{Variable}'.", captureStderrAs);
            }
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
                LogStandardOutput = logStandardOutput,
                CapturedError = capturedError,
                LogStandardError = logStandardError,
                EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables),
                StandardInput = options.GetOptional("standardInput", StandardInput),
                SuccessExitCodes = options.GetIntList("successExitCodes", SuccessExitCodes),
            },
            cancellationToken,
            workingDirectory).ConfigureAwait(false);

        if (captureStdoutAs is not null)
        {
            context.Workflow.SetVariable(captureStdoutAs, capturedOutput!.ToString().Trim());
        }

        if (captureStderrAs is not null)
        {
            context.Workflow.SetVariable(captureStderrAs, capturedError!.ToString().Trim());
        }

        if (captureExitCodeAs is not null)
        {
            context.Workflow.SetVariable(captureExitCodeAs, exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        bool IsSecret(string? variable) => variable is not null && context.Workflow.IsSecret(variable);
    }

    /// <summary>The variables named by <c>captureStdoutAs</c>, <c>captureStderrAs</c> and <c>captureExitCodeAs</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        foreach (var (property, name) in new[] { (CaptureStdoutAs, "captureStdoutAs"), (CaptureStderrAs, "captureStderrAs"), (CaptureExitCodeAs, "captureExitCodeAs") })
        {
            var variable = property.IsSet ? property.Template : inputs.GetValueOrDefault(name);
            if (!string.IsNullOrWhiteSpace(variable))
            {
                yield return variable;
            }
        }
    }

    /// <summary>The <c>command</c>.</summary>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) =>
        (Command.IsSet ? Command.Template : inputs.GetValueOrDefault("command")) is { } command ? [command] : [];

    internal IReadOnlyList<string> ResolveArguments(StepContext context) => ResolveArguments(Options(context));

    private IReadOnlyList<string> ResolveArguments(TaskOptions options) =>
        options.GetList("arguments", Arguments, CommandLineTokenizer.Split);

    private static TaskOptions Options(StepContext context) =>
        new(context, "command", "arguments", "workingDirectory", "captureStdoutAs", "captureStderrAs", "logOutput", "environmentVariables", "standardInput", "successExitCodes", "captureExitCodeAs");
}
