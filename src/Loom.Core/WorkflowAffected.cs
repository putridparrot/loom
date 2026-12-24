using System.Collections.Concurrent;

namespace Loom.Core;

public sealed partial class Workflow
{
    /// <summary>Which targets of a run <c>--affected-since</c> or <c>--affected-files</c> keeps.</summary>
    /// <param name="Changes">The changed files it was worked out from.</param>
    /// <param name="Running">The targets to run.</param>
    /// <param name="Reasons">Why each target runs or doesn't, for <c>--dry-run</c>.</param>
    /// <param name="OnlyNeeded">Those of <paramref name="Running"/> that run only because another target needs them.</param>
    /// <param name="Warnings">What couldn't be worked out, such as a project reference that needs MSBuild.</param>
    /// <param name="HookFiles">In a git hook, the files each target is about, for <c>$(hook.files)</c>; else null.</param>
    private sealed record AffectedPlan(
        ChangedFiles Changes, IReadOnlySet<string> Running, IReadOnlyDictionary<string, string> Reasons,
        IReadOnlySet<string> OnlyNeeded, IReadOnlyCollection<string> Warnings, IReadOnlyDictionary<string, IReadOnlyList<string>>? HookFiles);

    private static bool RunsOnlyAffected(RunArguments options) =>
        options.Affected || options.AffectedFiles is not null || options.AffectedSince is not null || options.HookFiles is not null;

    private readonly List<string> _affectsEverything = [];

    // A file-based app (dotnet run workflow.loom.cs) knows the file it was built from; a compiled one doesn't.
    private readonly List<string> _workflowFiles =
        AppContext.GetData("EntryPointFilePath") is string { Length: > 0 } entryPoint ? [entryPoint] : [];

    /// <summary>
    /// Files that matter to every target, such as <c>global.json</c> or <c>Directory.Build.props</c>: with
    /// <c>--affected-since</c> or <c>--affected-files</c>, a change to one makes every target affected.
    /// The workflow file itself always counts, and so does each file a JSON project includes.
    /// </summary>
    /// <param name="patterns">File patterns, as <see cref="TargetBuilder.Paths"/> takes; at least one mustn't be an exclude.</param>
    public Workflow AffectsEverything(params string[] patterns)
    {
        if (patterns.Any(string.IsNullOrWhiteSpace) || (patterns.Length > 0 && patterns.All(pattern => pattern.StartsWith('!'))))
        {
            throw new LoomException("What affects everything needs at least one pattern that isn't an exclude, and none that is empty.");
        }

        _affectsEverything.AddRange(patterns);
        return this;
    }

    /// <summary>Adds files, as full paths, that define this workflow, so a change to one affects everything.</summary>
    internal Workflow DefinedIn(IEnumerable<string> files)
    {
        _workflowFiles.AddRange(files);
        return this;
    }

    /// <summary>
    /// Null when the run isn't limited to what a change affects. Needs the run's variables, for
    /// <c>$(name)</c> in a pattern, but not every parameter: one that only an unaffected target
    /// requires mustn't stop the run.
    /// </summary>
    private async Task<AffectedPlan?> ResolveAffectedAsync(
        RunArguments options, ConcurrentDictionary<string, string> variables, IEnumerable<string> templated, CancellationToken cancellationToken)
    {
        if (!RunsOnlyAffected(options))
        {
            return null;
        }

        var workingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory();
        var changes = options.HookFiles ?? (options.AffectedFiles is { } files
            ? ChangedFiles.FromList(files, workingDirectory)
            : await ChangedFiles.SinceAsync(
                options.AffectedSince ?? CiEnvironment.PullRequestTarget() ?? throw new LoomException(
                    "--affected needs a pull request build in Azure Pipelines or GitHub Actions, to know which branch to compare with. "
                    + "Elsewhere, name it: --affected-since origin/main."),
                options.AffectedUncommitted ?? CiEnvironment.Detect() == CiSystem.None,
                workingDirectory,
                _processes,
                cancellationToken).ConfigureAwait(false));

        // Every target the request reaches, dependencies first. --skip and --no-deps apply afterwards:
        // a change to a dependency affects what needs it, whether or not the dependency itself runs.
        var order = ResolveWaves(options with { Skip = [], NoDependencies = false }).SelectMany(wave => wave).ToList();
        var known = PatternVariables(options, variables, templated, order);
        return SelectAffected(changes, RequestedTargets(options), order, known, workingDirectory, options.HookFiles is null ? null : FilesOfItsOwn(changes, options.HookNotIn));
    }

    /// <summary>The files that aren't in another workflow's folder.</summary>
    private static List<string> FilesOfItsOwn(ChangedFiles changes, IReadOnlyList<string> otherFolders)
    {
        var prefixes = otherFolders.Select(folder => folder.TrimEnd('/') + "/").ToList();
        return changes.Files.Where(file => !prefixes.Any(prefix => file.StartsWith(prefix, FileGlob.PathComparison))).ToList();
    }

    /// <summary>A copy of the variables with those the patterns use resolved, as the run would resolve them.</summary>
    private ConcurrentDictionary<string, string> PatternVariables(
        RunArguments options, ConcurrentDictionary<string, string> variables, IEnumerable<string> templated, List<string> order)
    {
        var known = new ConcurrentDictionary<string, string>(variables, StringComparer.OrdinalIgnoreCase);
        var toResolve = templated.ToList();
        ResolveParameters(options, known, new HashSet<string>(), toResolve);

        var used = order.SelectMany(name => Patterns(_targets[name]).Concat(_targets[name].ProjectFiles)).Concat(_affectsEverything).SelectMany(VariableExpander.References).Where(known.ContainsKey);
        VariableExpander.ResolveReferences(known, toResolve, used);
        return known;
    }

    private static IReadOnlyList<string> Patterns(TargetBuilder target) =>
        target.PathPatterns.Count > 0 || target.ProjectFiles.Count > 0 ? target.PathPatterns : target.IncrementalSpec?.Inputs ?? [];

    /// <summary>
    /// A target is affected when a changed file is one it's about, or when something it depends on
    /// is affected, or by a file that affects everything. One with steps that says nothing about files runs, since Loom can't tell, but doesn't make
    /// what depends on it affected; one with neither only groups others, so it follows them.
    /// Whatever runs also needs everything it depends on.
    /// </summary>
    private AffectedPlan SelectAffected(
        ChangedFiles changes, IReadOnlyList<string> requested, List<string> order, IReadOnlyDictionary<string, string> variables, string workingDirectory, List<string>? hookFilesOfItsOwn)
    {
        var hookFiles = hookFilesOfItsOwn is not null ? new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) : null;
        var reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknownReasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        var affectsAll = FileAffectingEverything(changes, variables, workingDirectory);

        foreach (var name in order)
        {
            var target = _targets[name];
            var scope = ScopeOf(target, variables, workingDirectory, warnings);
            if (hookFiles is not null)
            {
                // One that doesn't say which files it's about gets them all, but for other workflows'.
                hookFiles[name] = scope.Description is null ? hookFilesOfItsOwn! : scope.Changed(changes, workingDirectory).Distinct(StringComparer.Ordinal).ToList();
            }

            if (affectsAll is not null)
            {
                changed.Add(name);
                reasons[name] = $"{affectsAll} changed, which affects everything";
            }
            else if (scope.Changed(changes, workingDirectory).FirstOrDefault() is { } file)
            {
                changed.Add(name);
                reasons[name] = $"{file} changed";
            }
            else if (target.Dependencies.FirstOrDefault(changed.Contains) is { } dependency)
            {
                changed.Add(name);
                reasons[name] = $"it depends on '{dependency}', which is affected";
            }
            else if (scope.Description is not null)
            {
                reasons[name] = $"no changed file {scope.Description}";
            }
            else if (target.Steps.Count > 0 && hookFilesOfItsOwn is { Count: 0 } && changes.Files.Count > 0)
            {
                reasons[name] = "every changed file is in another workflow's folder";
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

            if (scope.Description is null && target.Steps.Count == 0)
            {
                groups.Add(name);
            }

            if (unknown.Contains(name) && scope.UnknownVariable is not null)
            {
                unknownReasons[name] = $"its incremental inputs use $({scope.UnknownVariable}), which isn't known until the run";
            }
        }

        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var onlyNeeded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in requested)
        {
            Visit(name);
        }

        return new AffectedPlan(changes, running, reasons, onlyNeeded, warnings, hookFiles);

        void Visit(string name)
        {
            if (!visited.Add(name))
            {
                return;
            }

            onlyNeeded.Remove(name);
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
                    reasons[name] = unknownReasons.GetValueOrDefault(name, "it doesn't say which files it's about, so Loom can't tell");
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
                    onlyNeeded.Add(dependency);
                }

                Run(dependency);
            }
        }
    }

    private string? FileAffectingEverything(ChangedFiles changes, IReadOnlyDictionary<string, string> variables, string workingDirectory)
    {
        var workflowFiles = _workflowFiles
            .Select(file => ChangedFiles.RelativePath(workingDirectory, file))
            .ToHashSet(StringComparer.FromComparison(FileGlob.PathComparison));
        if (changes.Files.FirstOrDefault(workflowFiles.Contains) is { } workflowFile)
        {
            return workflowFile;
        }

        // With no patterns at all, everything would match.
        return _affectsEverything.Count == 0
            ? null
            : FileGlob.FirstMatch(workingDirectory, _affectsEverything.Select(pattern => VariableExpander.Expand(pattern, variables)), changes.InWorkingDirectory);
    }

    /// <summary>The files a target is about.</summary>
    /// <param name="Patterns">Its patterns, expanded.</param>
    /// <param name="Folders">Full paths of folders whose every file counts, unless an exclude in <paramref name="Patterns"/> matches it.</param>
    /// <param name="Description">What a changed file would have to do, after "no changed file"; null when the target doesn't say.</param>
    /// <param name="UnknownVariable">The variable that stops Loom knowing, if that's why it doesn't.</param>
    private sealed record TargetScope(IReadOnlyList<string> Patterns, IReadOnlyList<string> Folders, string? Description, string? UnknownVariable = null)
    {
        /// <summary>The changed files it's about; one can be listed twice.</summary>
        public IEnumerable<string> Changed(ChangedFiles changes, string workingDirectory)
        {
            // Only excludes means "everything else", unless there are folders for them to exclude from.
            var excludes = Patterns.Where(pattern => pattern.StartsWith('!')).ToList();
            var matchesByItself = Patterns.Count > excludes.Count || (Patterns.Count > 0 && Folders.Count == 0);
            var matches = matchesByItself ? FileGlob.Matching(workingDirectory, Patterns, changes.InWorkingDirectory) : [];
            if (Folders.Count == 0)
            {
                return matches;
            }

            var prefixes = Folders.Select(folder => Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar).ToList();
            var inFolders = changes.Files
                .Where(file => Path.GetFullPath(file, Path.GetFullPath(workingDirectory)) is var full && prefixes.Any(prefix => full.StartsWith(prefix, FileGlob.PathComparison)))
                .ToList();

            // A pattern can't match a file outside the working directory, so it can't exclude one either.
            return matches.Concat(excludes.Count == 0
                ? inFolders
                : inFolders.Where(file => file.StartsWith("../", StringComparison.Ordinal))
                    .Concat(FileGlob.Matching(workingDirectory, excludes, inFolders.Where(file => !file.StartsWith("../", StringComparison.Ordinal)))));
        }
    }

    private static TargetScope ScopeOf(TargetBuilder target, IReadOnlyDictionary<string, string> variables, string workingDirectory, ICollection<string> warnings)
    {
        var patterns = ExpandPatterns(target, variables, out var unknownVariable);
        var descriptions = new List<string>();
        if (patterns.Count > 0)
        {
            descriptions.Add($"matches {string.Join(", ", patterns)}");
        }

        var folders = new List<string>();
        foreach (var projectFile in target.ProjectFiles)
        {
            try
            {
                var project = VariableExpander.Expand(projectFile, variables);
                folders.AddRange(ProjectFolders.Find(Path.GetFullPath(project, Path.GetFullPath(workingDirectory)), warnings));
                descriptions.Add($"is in the folder of {project} or a project it references");
            }
            catch (LoomException ex)
            {
                throw new LoomException($"Target '{target.Name}': project: {ex.Message}");
            }
        }

        // An included file in a project's own folder is about that project. One beside the working
        // directory's own files, or outside it, is shared, so where it is says nothing.
        if (descriptions.Count == 0 && unknownVariable is null && target.Steps.Count > 0 && target.IncludedFrom is { } includedFrom)
        {
            var folder = Path.GetDirectoryName(includedFrom)!;
            var relative = ChangedFiles.RelativePath(workingDirectory, folder);
            if (relative != "." && relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                folders.Add(folder);
                descriptions.Add($"is in {relative}, the folder of the file that defines it");
            }
        }

        return new TargetScope(patterns, folders, descriptions.Count == 0 ? null : string.Join(", or ", descriptions), unknownVariable);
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
