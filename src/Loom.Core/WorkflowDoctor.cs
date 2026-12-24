using System.Collections.Concurrent;

namespace Loom.Core;

public sealed partial class Workflow
{
    /// <summary>
    /// Checks that this machine has what a run needs, for <c>--doctor</c>, without running anything. What
    /// the requested targets need is a failure if it's missing; what only other targets need is a warning,
    /// so a machine that only builds doesn't fail for want of what deploying takes.
    /// </summary>
    private async Task<int> RunDoctorAsync(RunArguments options, CancellationToken cancellationToken)
    {
        DoctorReport report;
        SecretRedactor redactor;
        try
        {
            (report, redactor) = await DiagnoseAsync(options, cancellationToken).ConfigureAwait(false);
        }
        catch (LoomException ex)
        {
            Console.Error.WriteLine($"loom: {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CancelledExitCode;
        }

        return report.Print(options.Json, redactor.Redact);
    }

    private async Task<(DoctorReport Report, SecretRedactor Redactor)> DiagnoseAsync(RunArguments options, CancellationToken cancellationToken)
    {
        RejectUnknownRequiredParameters();

        // Without a default target, there's no run to ask about but one of everything.
        var everything = options.Targets.Count == 0 && _defaultTargetName is null && _targets.Count != 1;
        var all = options with { Targets = _targets.Values.Select(target => target.Name).ToList() };
        var plan = Names(everything ? all : options);
        var others = options.Targets.Count > 0 ? [] : Names(all with { NoDependencies = false }).Except(plan, StringComparer.OrdinalIgnoreCase).ToList();

        var checks = new List<DoctorCheck>();
        var secretKeys = new HashSet<string>(_secretKeys, StringComparer.OrdinalIgnoreCase);
        try
        {
            (options, var environmentFile, var count) = WithEnvironmentFileValues(options);
            options = WithUserSecretValues(options, secretKeys);
            if (environmentFile is not null)
            {
                checks.Add(new DoctorCheck("environment", DoctorStatus.Ok, $"{count} variable(s) from {Path.GetFileName(environmentFile)}"));
            }
        }
        catch (LoomException ex)
        {
            checks.Add(new DoctorCheck("environment", DoctorStatus.Fail, ex.Message));
        }

        var variables = MergeVariables(_variables, options.VariableOverrides);
        var templated = _variables.Keys.Where(key => !options.VariableOverrides.ContainsKey(key)).ToList();
        var missing = ResolveParameters(options, variables, plan.Concat(others).ToHashSet(StringComparer.OrdinalIgnoreCase), templated);
        try
        {
            VariableExpander.ResolveReferences(variables, templated);
        }
        catch (LoomException ex) when (missing.Count == 0)
        {
            checks.Add(new DoctorCheck("variables", DoctorStatus.Fail, ex.Message));
        }
        catch (LoomException)
        {
            // It may only be for want of a parameter, which is reported below.
        }

        var redactor = new SecretRedactor(secretKeys, variables);
        var context = new WorkflowContext
        {
            WorkingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory(),
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            VariableOverrides = options.VariableOverrides,
            Variables = variables,
            Redactor = redactor,
            Processes = _processes,
        };

        var steps = plan.Concat(others).SelectMany(name => StepsOf(_targets[name], context))
            .Concat(_finallySteps.Select(step => (FinallyLabel, step, false)));
        var (programs, notChecked) = Programs.Find(steps, variables);
        var isCSharp = _workflowFiles is [var file, ..] && file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        var needsDotNet = programs.FirstOrDefault(program => string.Equals(program.Name, "dotnet", StringComparison.OrdinalIgnoreCase));

        checks.AddRange(CheckLoomVersion(isCSharp));
        if (isCSharp || needsDotNet?.Path is not null)
        {
            var sdk = await DotNetSdk.CheckAsync(context.WorkingDirectory, _processes, minimum: null, cancellationToken).ConfigureAwait(false);
            checks.Add(sdk.Status == DoctorStatus.Fail && (needsDotNet is null || !IsNeeded(needsDotNet))
                ? sdk with { Status = DoctorStatus.Warning, Message = sdk.Message + (needsDotNet is null ? "" : NeededBy(needsDotNet)) }
                : sdk);
        }

        checks.AddRange(programs.Where(program => program != needsDotNet || program.Path is null).Select(CheckProgram));
        checks.AddRange(CheckParameters(missing, plan));
        if (await CheckHooksAsync(cancellationToken).ConfigureAwait(false) is { } hooks)
        {
            checks.Add(hooks);
        }

        var about = everything ? "every target" : $"target{(RequestedTargets(options).Count > 1 ? "s" : "")} {Quoted(RequestedTargets(options))}";
        return (new DoctorReport(Name, about, checks, notChecked), redactor);

        List<string> Names(RunArguments which) => ResolveWaves(which).SelectMany(wave => wave).ToList();

        bool IsNeeded(ProgramNeed program) =>
            program.NeededBy.Except(program.Conditional).Any(target => target == FinallyLabel || plan.Contains(target, StringComparer.OrdinalIgnoreCase));

        string NeededBy(ProgramNeed program) => IsNeeded(program)
            ? $"; needed by {Quoted(program.NeededBy.Where(target => target == FinallyLabel || plan.Contains(target, StringComparer.OrdinalIgnoreCase)))}"
            : $"; only {Quoted(program.NeededBy)} would use it{(program.Conditional.Count == program.NeededBy.Count ? ", if a condition holds" : "")}";

        DoctorCheck CheckProgram(ProgramNeed program) => program switch
        {
            { Path: { } path } => new DoctorCheck(program.Name, DoctorStatus.Ok, path),
            { IsPath: true } => new DoctorCheck(program.Name, DoctorStatus.Warning, "isn't there now, which is fine if an earlier step makes it" + NeededBy(program)),
            _ => new DoctorCheck(program.Name, IsNeeded(program) ? DoctorStatus.Fail : DoctorStatus.Warning, "not found" + NeededBy(program), Programs.Fix(program.Name)),
        };
    }

    /// <summary>A target's steps, each with whether it only runs if a condition holds.</summary>
    private static IEnumerable<(string Target, StepDefinition Step, bool Conditional)> StepsOf(TargetBuilder target, WorkflowContext context)
    {
        bool conditional;
        try
        {
            conditional = target.Condition is not null && !target.Condition(context);
        }
        catch (Exception)
        {
            // It may need a value that only a run has.
            conditional = true;
        }

        return target.Steps.Concat(target.FinallySteps).Select(step => (target.Name, step, conditional));
    }

    private static IEnumerable<DoctorCheck> CheckLoomVersion(bool isCSharp)
    {
        if (!isCSharp || Environment.GetEnvironmentVariable(LoomVersion.CliVariable) is not { Length: > 0 } cli)
        {
            yield break;
        }

        var own = LoomVersion.Package;
        yield return own == cli || LoomVersion.Parse(own) is not { } ownVersion || LoomVersion.Parse(cli) is not { } cliVersion
            ? new DoctorCheck("Loom", DoctorStatus.Ok, own)
            : new DoctorCheck(
                "Loom",
                DoctorStatus.Warning,
                $"the workflow uses {own}, and this 'loom' is {cli}",
                ownVersion < cliVersion
                    ? $"To use the same one, change the workflow's #:package lines to {cli}."
                    : $"To use the same one, update the tool: dotnet tool update --global LoomRunner.Cli --version {own}");
    }

    private IEnumerable<DoctorCheck> CheckParameters(List<(WorkflowParameter Parameter, List<string> NeededBy)> missing, List<string> plan)
    {
        foreach (var (parameter, neededBy) in missing)
        {
            var needed = neededBy.Count == 0 || neededBy.Any(target => plan.Contains(target, StringComparer.OrdinalIgnoreCase));
            var by = neededBy.Count == 0 ? "" : needed
                ? $"; needed by {Quoted(neededBy.Where(target => plan.Contains(target, StringComparer.OrdinalIgnoreCase)))}"
                : $"; only {Quoted(neededBy)} would use it";
            yield return new DoctorCheck(
                parameter.Name,
                needed ? DoctorStatus.Fail : DoctorStatus.Warning,
                $"this parameter has no value{by}{(parameter.Description is null ? "" : $" ({parameter.Description})")}",
                $"Use --set {parameter.Name}=<value>{(parameter.FromEnvironment is null ? "" : $", or set the environment variable {parameter.FromEnvironment}")}.");
        }

        if (_parameters.Count > 0 && missing.Count == 0)
        {
            yield return new DoctorCheck("parameters", DoctorStatus.Ok, $"{_parameters.Count} with a value: {string.Join(", ", _parameters.Select(parameter => parameter.Name))}");
        }
    }

    private async Task<DoctorCheck?> CheckHooksAsync(CancellationToken cancellationToken)
    {
        const string name = "git hooks";
        if (_hooks.Count == 0 || GitHooks.TurnedOff || _workflowFiles is not [var workflow, ..])
        {
            return null;
        }

        var hooks = _hooks.Keys.Order(StringComparer.Ordinal).ToList();
        try
        {
            var state = await GitHooks.StateAsync(hooks, Path.GetFullPath(workflow), _processes, cancellationToken).ConfigureAwait(false);
            return state switch
            {
                { InRepository: false } => new DoctorCheck(name, DoctorStatus.Warning, "this isn't a git repository, so they can't be installed"),
                { OtherPath: { } other } => new DoctorCheck(name, DoctorStatus.Warning, $"git takes its hooks from '{other}' (core.hooksPath), so Loom's only run if those run them"),
                { NotInstalled.Count: > 0 } => new DoctorCheck(
                    name, DoctorStatus.Warning, $"not installed in this clone: {string.Join(", ", state.NotInstalled)}", $"Run: loom hooks install {ForCommandLine(workflow)}"),
                _ => new DoctorCheck(name, DoctorStatus.Ok, $"installed: {string.Join(", ", hooks)}"),
            };
        }
        catch (Exception ex) when (ex is LoomException or IOException or UnauthorizedAccessException)
        {
            return new DoctorCheck(name, DoctorStatus.Warning, $"couldn't tell whether they're installed: {ex.Message}");
        }
    }

    /// <summary>A file as it could be typed after a command, from the current directory.</summary>
    private static string ForCommandLine(string path)
    {
        var file = ChangedFiles.RelativePath(Directory.GetCurrentDirectory(), path);
        return file.Contains(' ') ? $"\"{file}\"" : file;
    }

    private static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(name => name == FinallyLabel ? "the workflow's finally steps" : $"'{name}'"));
}
