using System.Collections.Concurrent;

namespace Loom.Core;

public sealed partial class Workflow
{
    /// <summary>Which targets of a run <c>--affected-since</c> or <c>--affected-files</c> keeps.</summary>
    /// <param name="Changes">The changed files it was worked out from.</param>
    /// <param name="Running">The targets to run.</param>
    /// <param name="Reasons">Why each target runs or doesn't, for <c>--dry-run</c>.</param>
    private sealed record AffectedPlan(ChangedFiles Changes, IReadOnlySet<string> Running, IReadOnlyDictionary<string, string> Reasons);

    /// <summary>
    /// Null when the run isn't limited to what a change affects. Needs the run's variables, for
    /// <c>$(name)</c> in a pattern, but not every parameter: one that only an unaffected target
    /// requires mustn't stop the run.
    /// </summary>
    private async Task<AffectedPlan?> ResolveAffectedAsync(
        RunArguments options, ConcurrentDictionary<string, string> variables, IEnumerable<string> templated, CancellationToken cancellationToken)
    {
        if (options.AffectedFiles is null && options.AffectedSince is null)
        {
            return null;
        }

        var workingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory();
        var changes = options.AffectedFiles is { } files
            ? ChangedFiles.FromList(files, workingDirectory)
            : await ChangedFiles.SinceAsync(
                options.AffectedSince!,
                options.AffectedUncommitted ?? CiEnvironment.Detect() == CiSystem.None,
                workingDirectory,
                _processes,
                cancellationToken).ConfigureAwait(false);

        // Every target the request reaches, dependencies first. --skip and --no-deps apply afterwards:
        // a change to a dependency affects what needs it, whether or not the dependency itself runs.
        var order = ResolveWaves(options with { Skip = [], NoDependencies = false }).SelectMany(wave => wave).ToList();
        var known = PatternVariables(options, variables, templated, order);
        return SelectAffected(changes, RequestedTargets(options), order, known, workingDirectory);
    }

    /// <summary>A copy of the variables with those the patterns use resolved, as the run would resolve them.</summary>
    private ConcurrentDictionary<string, string> PatternVariables(
        RunArguments options, ConcurrentDictionary<string, string> variables, IEnumerable<string> templated, List<string> order)
    {
        var known = new ConcurrentDictionary<string, string>(variables, StringComparer.OrdinalIgnoreCase);
        var toResolve = templated.ToList();
        ResolveParameters(options, known, new HashSet<string>(), toResolve);

        var used = order.SelectMany(name => Patterns(_targets[name])).SelectMany(VariableExpander.References).Where(known.ContainsKey);
        VariableExpander.ResolveReferences(known, toResolve, used);
        return known;
    }

    private static IReadOnlyList<string> Patterns(TargetBuilder target) =>
        target.PathPatterns.Count > 0 ? target.PathPatterns : target.IncrementalSpec?.Inputs ?? [];

    /// <summary>
    /// A target is affected when a changed file matches its patterns, or when something it depends
    /// on is affected. One with steps but no patterns runs, since Loom can't tell, but doesn't make
    /// what depends on it affected; one with neither only groups others, so it follows them.
    /// Whatever runs also needs everything it depends on.
    /// </summary>
    private AffectedPlan SelectAffected(
        ChangedFiles changes, IReadOnlyList<string> requested, List<string> order, IReadOnlyDictionary<string, string> variables, string workingDirectory)
    {
        var reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknownReasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in order)
        {
            var target = _targets[name];
            var patterns = ExpandPatterns(target, variables, out var unknownVariable);

            if (patterns.Count > 0 && FileGlob.FirstMatch(workingDirectory, patterns, changes.Files) is { } file)
            {
                changed.Add(name);
                reasons[name] = $"{file} changed";
            }
            else if (target.Dependencies.FirstOrDefault(changed.Contains) is { } dependency)
            {
                changed.Add(name);
                reasons[name] = $"it depends on '{dependency}', which is affected";
            }
            else if (patterns.Count > 0)
            {
                reasons[name] = $"no changed file matches {string.Join(", ", patterns)}";
            }
            else if (target.Steps.Count > 0)
            {
                unknown.Add(name);
                reasons[name] = "nothing that needs it is affected";
            }
            else
            {
                reasons[name] = "nothing it depends on is affected";
            }

            if (patterns.Count == 0 && target.Steps.Count == 0)
            {
                groups.Add(name);
            }

            if (unknown.Contains(name) && unknownVariable is not null)
            {
                unknownReasons[name] = $"its incremental inputs use $({unknownVariable}), which isn't known until the run";
            }
        }

        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in requested)
        {
            Visit(name);
        }

        return new AffectedPlan(changes, running, reasons);

        void Visit(string name)
        {
            if (!visited.Add(name))
            {
                return;
            }

            if (groups.Contains(name))
            {
                foreach (var dependency in _targets[name].Dependencies)
                {
                    Visit(dependency);
                }

                if (_targets[name].Dependencies.FirstOrDefault(running.Contains) is { } first && running.Add(name))
                {
                    reasons[name] = $"it groups '{first}', which runs";
                }
            }
            else if (changed.Contains(name) || unknown.Contains(name))
            {
                if (unknown.Contains(name))
                {
                    reasons[name] = unknownReasons.GetValueOrDefault(name, "it has no paths, so Loom can't tell");
                }

                Run(name);
            }
        }

        void Run(string name)
        {
            if (!running.Add(name))
            {
                return;
            }

            foreach (var dependency in _targets[name].Dependencies)
            {
                if (!changed.Contains(dependency) && !running.Contains(dependency))
                {
                    reasons[dependency] = $"'{name}' needs it";
                }

                Run(dependency);
            }
        }
    }

    // A pattern in .Paths must be known now. An incremental input may use a variable an earlier step
    // sets, which works when it's checked during the run; here it means Loom can't tell.
    private static IReadOnlyList<string> ExpandPatterns(TargetBuilder target, IReadOnlyDictionary<string, string> variables, out string? unknownVariable)
    {
        unknownVariable = null;
        var patterns = Patterns(target);
        if (target.PathPatterns.Count == 0
            && patterns.SelectMany(VariableExpander.References).FirstOrDefault(name => !variables.ContainsKey(name)) is { } missing)
        {
            unknownVariable = missing;
            return [];
        }

        try
        {
            return patterns.Select(pattern => VariableExpander.Expand(pattern, variables)).ToList();
        }
        catch (LoomException ex)
        {
            throw new LoomException($"Target '{target.Name}': paths: {ex.Message}");
        }
    }
}
