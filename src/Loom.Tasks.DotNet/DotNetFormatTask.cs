using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>
/// Runs <c>dotnet format</c>. With <see cref="VerifyNoChanges"/> it changes nothing and fails when
/// a file isn't formatted, which makes it a CI check.
/// </summary>
[TaskDescription("Runs dotnet format. With verifyNoChanges it changes nothing and fails when a file isn't formatted, which makes it a CI check.")]
public sealed class DotNetFormatTask : ITask, IRunsPrograms
{
    // "dotnet format --verify-no-changes" exits with 2 when a file would change.
    private const int ChangesNeededExitCode = 2;

    public string Name => "dotnet-format";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["dotnet"];

    /// <summary>The project or solution. Defaults to the one in the working directory.</summary>
    [TaskInput(Description = "The project or solution. Defaults to the one in the working directory.")]
    public InputString Project { get; init; }

    /// <summary>Check only: fail if a file isn't formatted, without changing it. Defaults to false.</summary>
    [TaskInput(Description = "Only check: fail if a file isn't formatted, without changing it. Defaults to false.")]
    public bool? VerifyNoChanges { get; init; }

    /// <summary>The lowest severity of analyzer diagnostic to fix or report: <c>info</c>, <c>warn</c> or <c>error</c>.</summary>
    [TaskInput(Description = "The lowest analyzer severity to fix or report: info, warn or error.")]
    public InputString Severity { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for dotnet.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = Options(context);
        var arguments = BuildArguments(options);
        var verify = options.GetBool("verifyNoChanges", VerifyNoChanges);

        var exitCode = await ProcessRunner.RunAsync(
            context,
            "dotnet",
            arguments,
            new ProcessRunOptions { EnvironmentVariables = DotNetCli.WithDefaults(options.GetEnvironment("environmentVariables", EnvironmentVariables)) },
            cancellationToken).ConfigureAwait(false);

        if (verify && exitCode == ChangesNeededExitCode)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': some files aren't formatted (see above). Run 'dotnet format' to fix them.");
        }

        if (exitCode != 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'dotnet format' exited with code {exitCode}.");
        }
    }

    internal List<string> BuildArguments(StepContext context) => BuildArguments(Options(context));

    private List<string> BuildArguments(TaskOptions options)
    {
        var arguments = new List<string> { "format" };
        if (options.GetOptional("project", Project) is { } project)
        {
            arguments.Add(project);
        }

        if (options.GetBool("verifyNoChanges", VerifyNoChanges))
        {
            arguments.Add("--verify-no-changes");
        }

        DotNetCli.AddOption(arguments, "--severity", options.GetOptional("severity", Severity));
        return arguments;
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "project", "verifyNoChanges", "severity", "environmentVariables");
}
