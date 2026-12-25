using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Loom.Core;

public sealed partial class Workflow
{
    private enum DryRunStatus
    {
        Runs,
        ConditionNotMet,
        UpToDate,
    }

    /// <summary>A target in the plan. <see cref="Steps"/> and <see cref="FinallySteps"/> are those it has even when <see cref="Status"/> says it's skipped.</summary>
    /// <param name="ConditionError">Why its condition couldn't be evaluated, which leaves it in the plan; else null.</param>
    private sealed record DryRunTarget(TargetBuilder Target, DryRunStatus Status, string? ConditionError, IReadOnlyList<StepDefinition> Steps, IReadOnlyList<StepDefinition> FinallySteps);

    /// <summary>What <c>--dry-run</c> reports, as text or JSON. Nothing in it is redacted yet.</summary>
    private sealed record DryRunPlan(
        IReadOnlyList<string> Requested, IReadOnlyList<IReadOnlyList<DryRunTarget>> Waves,
        IReadOnlyList<PlanFinding> Problems, IReadOnlyList<PlanFinding> Unknowns,
        IReadOnlyList<string> Collisions, IReadOnlyList<string> SetInOrder, IReadOnlyList<ProgramNeed> ProgramsNotFound);

    /// <param name="missingParameters">Problems with parameters, found before there was a plan.</param>
    private DryRunPlan BuildDryRun(RunArguments options, List<List<string>> waves, ConcurrentDictionary<string, string> variables, SecretRedactor redactor, AffectedPlan? affected, IEnumerable<PlanFinding> missingParameters)
    {
        var evaluationContext = new WorkflowContext
        {
            WorkingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory(),
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            VariableOverrides = options.VariableOverrides,
            Variables = variables,
            Redactor = redactor,
            Processes = _processes,
        };

        var planned = new List<PlannedStep>();
        var plannedWaves = waves.Select(wave => (IReadOnlyList<DryRunTarget>)wave.Select(PlanTarget).ToList()).ToList();
        planned.AddRange(_finallySteps.Select(step => new PlannedStep("(finally)", step, Target: null)));

        var findings = PlanCheck.Check(planned.Select(item => (item.Location, item.Step)), variables, inHook: affected?.HookFiles is not null);
        var (collisions, setInOrder) = FindCollisions();
        return new DryRunPlan(
            RequestedTargets(options),
            plannedWaves,
            [.. missingParameters, .. findings.Where(finding => finding.IsError)],
            findings.Where(finding => !finding.IsError).ToList(),
            collisions,
            setInOrder,
            FindProgramsNotFound());

        DryRunTarget PlanTarget(string targetName)
        {
            var target = _targets[targetName];
            var status = DryRunStatus.Runs;
            string? conditionError = null;
            try
            {
                if (target.Condition is not null && !target.Condition(evaluationContext))
                {
                    status = DryRunStatus.ConditionNotMet;
                }
            }
            catch (Exception ex)
            {
                // May depend on a variable only set at runtime, so report it but keep planning.
                conditionError = ex.Message;
            }

            if (status == DryRunStatus.Runs && IsUpToDateForDryRun(target))
            {
                status = DryRunStatus.UpToDate;
            }

            // Its finally steps run only once one of its own has started.
            var steps = target.Steps.Where(step => options.OnlyStep is null || StepMatches(step, options.OnlyStep)).ToList();
            List<StepDefinition> finallySteps = steps.Count == 0 ? [] : [.. target.FinallySteps];
            if (status == DryRunStatus.Runs)
            {
                planned.AddRange(steps.Select(step => new PlannedStep($"[{targetName}]", step, targetName, target.RunStepsConcurrently)));
                planned.AddRange(finallySteps.Select(step => new PlannedStep($"[{targetName}] (finally)", step, targetName)));
            }

            return new DryRunTarget(target, status, conditionError, steps, finallySteps);
        }

        // Inputs a dependency would produce aren't there yet, so this can say "runs" for a target a
        // real run would skip, but never the other way round. A check that fails just means "runs".
        bool IsUpToDateForDryRun(TargetBuilder target)
        {
            if (target.IncrementalSpec is not { } spec || options.OnlyStep is not null || options.Force)
            {
                return false;
            }

            try
            {
                var state = new IncrementalState(evaluationContext.WorkingDirectory);
                var fingerprint = state.Fingerprint(spec, target.Steps.Concat(target.FinallySteps), variables);
                return state.IsUpToDate(target.Name, fingerprint, spec, variables);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Not problems: the run works, but perhaps not with the value that was meant.
        (IReadOnlyList<string> Warnings, IReadOnlyList<string> SetInOrder) FindCollisions()
        {
            var declared = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in _variables.Keys)
            {
                declared[name] = "variable";
            }

            foreach (var parameter in _parameters)
            {
                declared[parameter.Name] = "parameter";
            }

            var dependencies = waves.SelectMany(wave => wave)
                .ToDictionary(name => name, name => (IReadOnlyList<string>)_targets[name].Dependencies, StringComparer.OrdinalIgnoreCase);
            return VariableCollisions.Find(planned, dependencies, variables, options.VariableOverrides, declared);
        }

        // Not a problem with the plan, which may be for another machine: a build agent, say.
        IReadOnlyList<ProgramNeed> FindProgramsNotFound() =>
            _processes is SystemProcessRunner
                ? Programs.Find(planned.Select(item => (item.Location, item.Step, false)), variables).Needs.Where(program => program.Path is null && !program.IsPath).ToList()
                : [];
    }

    private void PrintDryRun(DryRunPlan dryRun, RunArguments options, IReadOnlyDictionary<string, string> variables, SecretRedactor redactor, string? environmentFile, List<string> plan, AffectedPlan? affected)
    {
        Console.WriteLine($"Dry run for target{(dryRun.Requested.Count > 1 ? "s" : "")} {string.Join(", ", dryRun.Requested.Select(name => $"'{name}'"))} - nothing will be executed:");
        if (options.Skip.Count > 0)
        {
            Console.WriteLine($"Skipped with --skip: {string.Join(", ", options.Skip)}");
        }

        if (environmentFile is not null)
        {
            Console.WriteLine($"Variables for the '{(variables.TryGetValue("environment", out var environment) ? environment : "")}' environment from {environmentFile}");
        }

        var asking = dryRun.Waves.SelectMany(wave => wave).Where(item => item.Target.ConfirmationMessage is not null).Select(item => $"'{item.Target.Name}'").ToList();
        if (asking.Count > 0)
        {
            Console.WriteLine($"Asks before running: {string.Join(", ", asking)} (--yes runs them without asking)");
        }

        if (affected is not null)
        {
            Console.WriteLine($"{affected.Changes.Files.Count} changed file(s) {affected.Changes.Source}:");
            foreach (var name in plan)
            {
                Console.WriteLine($"  [{name}] {(affected.Running.Contains(name) ? "runs" : "not affected")}: {redactor.Redact(affected.Reasons[name])}");
            }

            foreach (var warning in affected.Warnings)
            {
                Console.WriteLine($"  Warning: {redactor.Redact(warning)}");
            }
        }

        Console.WriteLine();

        for (var waveIndex = 0; waveIndex < dryRun.Waves.Count; waveIndex++)
        {
            var wave = dryRun.Waves[waveIndex];
            var concurrencyNote = wave.Count > 1 ? " (these targets run concurrently)" : "";
            Console.WriteLine($"Wave {waveIndex + 1}{concurrencyNote}:");

            // Targets in one wave that share a resource take turns, in whatever order they get to it.
            foreach (var sharing in wave
                .SelectMany(item => item.Target.ExclusiveResources.Select(resource => (Resource: resource, Target: item.Target.Name)))
                .GroupBy(pair => pair.Resource, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1))
            {
                Console.WriteLine($"  {string.Join(", ", sharing.Select(pair => pair.Target))} take turns: each needs '{sharing.Key}' to itself");
            }

            foreach (var target in wave)
            {
                PrintTarget(target);
            }

            Console.WriteLine();
        }

        if (_finallySteps.Count > 0)
        {
            Console.WriteLine("Finally (always runs):");
            foreach (var step in _finallySteps)
            {
                PrintStep("", step);
            }

            Console.WriteLine();
        }

        PrintSection("Problems (a real run would fail):", dryRun.Problems.Select(DescribeFinding));
        PrintSection("Unknown until run:", dryRun.Unknowns.Select(DescribeFinding));
        PrintSection("Variable name collisions:", dryRun.Collisions);
        PrintSection("Set more than once, in this order (the last value is kept):", dryRun.SetInOrder);
        PrintSection("Not on this machine:", dryRun.ProgramsNotFound.Select(program => $"{program.Name}, which {string.Join(", ", program.NeededBy)} would run. {Programs.Fix(program.Name)}"));
        Console.WriteLine(dryRun.Problems.Count switch
        {
            0 => "No problems found.",
            1 => "Found 1 problem.",
            _ => $"Found {dryRun.Problems.Count} problems.",
        });

        void PrintTarget(DryRunTarget item)
        {
            var name = item.Target.Name;
            if (item.ConditionError is not null)
            {
                Console.WriteLine($"  [{name}] (condition could not be evaluated: {redactor.Redact(item.ConditionError)})");
            }

            if (item.Status != DryRunStatus.Runs)
            {
                Console.WriteLine($"  [{name}] {(item.Status == DryRunStatus.UpToDate ? "(up to date: skipped)" : "(skipped: condition not met)")}");
                return;
            }

            var parallelNote = item.Target.RunStepsConcurrently ? " (steps run in parallel)" : "";
            if (item.Steps.Count == 0)
            {
                Console.WriteLine($"  [{name}]{parallelNote} (no steps)");
            }

            foreach (var step in item.Steps)
            {
                PrintStep($"[{name}]{parallelNote} ", step);
            }

            foreach (var step in item.FinallySteps)
            {
                PrintStep($"[{name}] (finally) ", step);
            }
        }

        void PrintStep(string prefix, StepDefinition step)
        {
            var displayName = redactor.Redact(VariableExpander.ExpandOrDefault(step.DisplayName, variables));
            var retrySuffix = RetryBackoff.DescribePlan(step.Retries, step.RetryDelay);
            var timeoutSuffix = step.Timeout is { } timeout ? $" (timeout {timeout})" : "";

            // A step's condition may use a value an earlier step sets, so it isn't evaluated here.
            var conditionSuffix = step.Condition is not null ? " (if its condition holds)" : "";
            var allowedSuffix = step.ContinueOnError ? " (allowed to fail)" : "";
            Console.WriteLine($"  {prefix}{displayName}{retrySuffix}{timeoutSuffix}{conditionSuffix}{allowedSuffix}");

            var names = PlanCheck.VariablesSet(step, variables);
            if (names.Count > 0)
            {
                Console.WriteLine($"      sets {redactor.Redact(string.Join(", ", names))}");
            }
        }

        static string DescribeFinding(PlanFinding finding) => $"{finding.Location}: {finding.Message}";

        void PrintSection(string heading, IEnumerable<string> lines)
        {
            var list = lines.ToList();
            if (list.Count == 0)
            {
                return;
            }

            Console.WriteLine(heading);
            foreach (var line in list)
            {
                Console.WriteLine($"  {redactor.Redact(line)}");
            }

            Console.WriteLine();
        }
    }

    /// <summary>
    /// What <c>--dry-run --json</c> prints, for editors and other tools: the same plan and findings as the
    /// text. A target that would be skipped still has its steps, with a <c>status</c> that says so.
    /// </summary>
    private string DryRunJson(DryRunPlan dryRun, IReadOnlyDictionary<string, string> variables, SecretRedactor redactor, AffectedPlan? affected)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteString("workflow", Name);
            json.WriteBoolean("ok", dryRun.Problems.Count == 0);
            WriteStrings(json, "requested", dryRun.Requested);

            json.WriteStartArray("targets");
            for (var waveIndex = 0; waveIndex < dryRun.Waves.Count; waveIndex++)
            {
                foreach (var item in dryRun.Waves[waveIndex])
                {
                    json.WriteStartObject();
                    json.WriteString("name", item.Target.Name);
                    json.WriteNumber("wave", waveIndex + 1);
                    json.WriteString("status", item.Status switch
                    {
                        DryRunStatus.ConditionNotMet => "conditionNotMet",
                        DryRunStatus.UpToDate => "upToDate",
                        _ => "runs",
                    });
                    WriteStringOrNull(json, "conditionError", item.ConditionError is null ? null : redactor.Redact(item.ConditionError));
                    WriteStrings(json, "dependsOn", item.Target.Dependencies);
                    WriteStrings(json, "exclusive", item.Target.ExclusiveResources);
                    json.WriteBoolean("confirm", item.Target.ConfirmationMessage is not null);
                    json.WriteBoolean("parallelSteps", item.Target.RunStepsConcurrently);
                    if (affected is not null)
                    {
                        json.WriteString("reason", redactor.Redact(affected.Reasons[item.Target.Name]));
                    }

                    WriteSteps("steps", item.Steps);
                    WriteSteps("finally", item.FinallySteps);
                    json.WriteEndObject();
                }
            }

            json.WriteEndArray();
            WriteSteps("finally", _finallySteps);
            WriteFindings("problems", dryRun.Problems);
            WriteFindings("unknownUntilRun", dryRun.Unknowns);
            WriteStrings(json, "collisions", dryRun.Collisions.Select(redactor.Redact));
            WriteStrings(json, "setInOrder", dryRun.SetInOrder.Select(redactor.Redact));

            json.WriteStartArray("programsNotFound");
            foreach (var program in dryRun.ProgramsNotFound)
            {
                json.WriteStartObject();
                json.WriteString("name", redactor.Redact(program.Name));
                WriteStrings(json, "neededBy", program.NeededBy.Select(redactor.Redact));
                json.WriteString("fix", redactor.Redact(Programs.Fix(program.Name)));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            WriteStrings(json, "warnings", affected?.Warnings.Select(redactor.Redact) ?? []);
            json.WriteEndObject();

            void WriteSteps(string name, IReadOnlyList<StepDefinition> steps)
            {
                json.WriteStartArray(name);
                foreach (var step in steps)
                {
                    json.WriteStartObject();
                    json.WriteString("name", redactor.Redact(VariableExpander.ExpandOrDefault(step.DisplayName, variables)));

                    // An inline step has no task, and may set variables it can't tell us about.
                    WriteStringOrNull(json, "task", step.Task is DelegateTask ? null : step.Task.Name);
                    WriteStrings(json, "sets", PlanCheck.VariablesSet(step, variables).Select(redactor.Redact));
                    json.WriteBoolean("conditional", step.Condition is not null);
                    json.WriteBoolean("continueOnError", step.ContinueOnError);
                    json.WriteNumber("retries", step.Retries);
                    if (step.Timeout is { } timeout)
                    {
                        json.WriteNumber("timeoutSeconds", timeout.TotalSeconds);
                    }
                    else
                    {
                        json.WriteNull("timeoutSeconds");
                    }

                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }

            void WriteFindings(string name, IReadOnlyList<PlanFinding> findings)
            {
                json.WriteStartArray(name);
                foreach (var finding in findings)
                {
                    json.WriteStartObject();
                    json.WriteString("location", redactor.Redact(finding.Location));
                    json.WriteString("message", redactor.Redact(finding.Message));
                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }
}
