namespace Loom.Core;

/// <summary>
/// The command-line options every workflow accepts, whether a C# workflow run with
/// <c>dotnet run workflow.loom.cs -- ...</c> or a <c>*.loom.json</c> project run with <c>loom run</c>.
/// </summary>
public sealed record RunArguments
{
    public string? WorkingDirectory { get; init; }

    /// <summary>The targets to run, with what they depend on; empty means the default target. <c>--target</c>, repeatable.</summary>
    public IReadOnlyList<string> Targets { get; init; } = [];

    /// <summary>The first of <see cref="Targets"/>; setting it runs just that target.</summary>
    public string? Target
    {
        get => Targets.Count > 0 ? Targets[0] : null;
        init => Targets = value is null ? [] : [value];
    }

    /// <summary>Targets to leave out of the run (<c>--skip</c>, repeatable). What depends on them still runs, as if they had succeeded.</summary>
    public IReadOnlyList<string> Skip { get; init; } = [];

    /// <summary>Run only the requested targets, not what they depend on (<c>--no-deps</c>).</summary>
    public bool NoDependencies { get; init; }

    /// <summary>
    /// Run only the targets affected by what changed between this ref's merge base with HEAD and
    /// HEAD, and what they need (<c>--affected-since</c>). See <see cref="TargetBuilder.Paths"/>.
    /// </summary>
    public string? AffectedSince { get; init; }

    /// <summary>
    /// In a pull request build in Azure Pipelines or GitHub Actions, <see cref="AffectedSince"/> the
    /// branch it would merge into (<c>--affected</c>). Anywhere else it's an error.
    /// </summary>
    public bool Affected { get; init; }

    /// <summary>
    /// With <see cref="AffectedSince"/> or <see cref="Affected"/>, whether uncommitted changes and untracked files count:
    /// <c>--uncommitted</c> or <c>--no-uncommitted</c>. Null means they do, except in CI.
    /// </summary>
    public bool? AffectedUncommitted { get; init; }

    /// <summary>
    /// Run only the targets affected by a change to these files, and what they need
    /// (<c>--affected-files</c>). Paths are absolute or relative to the working directory, and needn't
    /// exist. Null runs everything; an empty list means nothing changed. Wins over <see cref="AffectedSince"/>.
    /// </summary>
    public IReadOnlyList<string>? AffectedFiles { get; init; }

    /// <summary>Run this git hook's targets (see <see cref="Workflow.Hook(string, string[])"/>) instead of <see cref="Targets"/>, for the files it's about: <c>--hook</c>.</summary>
    public string? Hook { get; init; }

    /// <summary>The arguments git gave the hook: <c>--hook-arg</c>, repeatable.</summary>
    public IReadOnlyList<string> HookArguments { get; init; } = [];

    /// <summary>
    /// Folders of other workflows with hooks, relative to the working directory: <c>--hook-not-in</c>, repeatable.
    /// Files there don't count for a target that doesn't say which files it's about.
    /// </summary>
    public IReadOnlyList<string> HookNotIn { get; init; } = [];

    /// <summary>What git wrote to the hook's standard input, for a test; null reads the real one.</summary>
    internal string? HookInput { get; init; }

    /// <summary>This is a hook's run, once <see cref="Hook"/> has been worked out.</summary>
    internal bool InHook { get; init; }

    /// <summary>A line per target, with a target's own output only if it fails, as a hook shows.</summary>
    internal bool Brief { get; init; }

    /// <summary>The files the hook is about, once worked out; null when it isn't about any.</summary>
    internal ChangedFiles? HookFiles { get; init; }

    public string? OnlyStep { get; init; }

    public bool Verbose { get; init; }

    /// <summary>Overrides the workflow's own <c>ContinueOnError</c> default when set: <c>--continue-on-error</c> forces true, <c>--fail-fast</c> forces false.</summary>
    public bool? ContinueOnError { get; init; }

    /// <summary>Print the resolved plan (which targets/steps would run, and in what order/concurrency) without executing anything.</summary>
    public bool DryRun { get; init; }

    /// <summary>Run incremental targets even when they're up to date; see <see cref="TargetBuilder.Incremental"/>.</summary>
    public bool Force { get; init; }

    /// <summary>At most this many steps at once; overrides <see cref="Workflow.MaxParallel"/>. Null leaves it to the workflow.</summary>
    public int? MaxParallel { get; init; }

    /// <summary>Where to write a JSON report of the run (full path), or null for none.</summary>
    public string? ReportPath { get; init; }

    /// <summary>Where to write the full log of a run, debug included (full path), or null for none. An existing file is replaced.</summary>
    public string? LogFile { get; init; }

    /// <summary>Print the targets (with descriptions and dependencies) and parameters, then exit without running anything.</summary>
    public bool List { get; init; }

    /// <summary>
    /// Check that this machine has what the targets need, such as programs and parameters, then exit
    /// without running anything: <c>--doctor</c>, which <c>loom doctor</c> uses.
    /// </summary>
    public bool Doctor { get; init; }

    /// <summary>Print the targets and their dependencies as a Mermaid flowchart, then exit without running anything (<c>--graph</c>).</summary>
    public bool Graph { get; init; }

    /// <summary>With <see cref="List"/>, <see cref="DryRun"/> or <see cref="Doctor"/>: print it as JSON, for editors and other tools (<c>--json</c>).</summary>
    public bool Json { get; init; }

    /// <summary>Print usage, the options below, and the targets and parameters, then exit without running anything.</summary>
    public bool Help { get; init; }

    /// <summary>A description of the options <see cref="Parse(string[])"/> understands, one per line, for a host's help text.</summary>
    public const string OptionsHelp = """
          --target <name>              Run this target and what it depends on (default: the default target; repeatable)
          --skip <name>                Leave this target out; what depends on it still runs (repeatable)
          --no-deps                    Run only the requested targets, not what they depend on
          --affected-since <ref>       Run only the targets affected by what changed since this branch, tag
                                       or commit split from HEAD, and what they depend on
          --uncommitted                With --affected-since or --affected: count uncommitted changes too
                                       (default, except in CI; --no-uncommitted leaves them out)
          --affected-files <file>      The same, for the changed files listed in this file, one per line
                                       (- reads standard input)
          --affected                   In a pull request build: --affected-since its target branch
          --step <name>                Run only steps with this display name or task name
          --environment <name>         Shorthand for --set environment=<name>; also reads loom.<name>.json
                                       or loom.<name>.env, if there
          --set <name=value>           Set a variable or parameter (repeatable)
          --variables <file>           Set variables and parameters from a .json or .env file (repeatable;
                                       --set wins, then the later file)
          --working-directory <dir>    Base directory for relative paths
          --continue-on-error          Keep running what doesn't depend on a failure; --fail-fast stops at the first
          --verbose                    Enable debug-level logging
          --dry-run                    Print the plan without executing anything
          --force                      Run incremental targets even when they're up to date
          --max-parallel <n>           Run at most n steps at once (default: no limit, or the workflow's)
          --report <file>              Write a JSON report of the run: each target's and step's result
          --log-file <file>            Also write the full log, debug included, to this file (replacing it)
          --list                       List the targets and parameters (with --affected and the like, only
                                       the targets that would run)
          --doctor                     Check that this machine has what the targets need: programs, the .NET SDK,
                                       parameters and git hooks
          --json                       With --list, --dry-run or --doctor: print it as JSON, for tools
          --graph                      Print the targets and their dependencies as a Mermaid flowchart
                                       (with --target, only what it pulls in)
          --ci <auto|none|azure|github>
                                       Which CI system's annotations and log groups to emit (default: auto, which
                                       detects Azure Pipelines and GitHub Actions)
          --no-ci-summary              Don't add a table of the run's targets to the CI run's summary page
          --group-output               Print each target's log as one block when it finishes, so targets
                                       running at once don't interleave (--no-group-output: as it happens)
          --hook <name>                Run a git hook's targets, for the files it's about; 'loom hooks' uses it
                                       (--hook-arg <value>: an argument git gave the hook; repeatable)
                                       (--hook-not-in <folder>: another workflow's folder; repeatable)
          --yes, -y                    Run targets that need confirmation without asking (for CI)
          --help, -h                   Show this help
        """;

    /// <summary>
    /// Which CI system's logging commands to emit (annotations and a log group per step). Null
    /// means detect it with <see cref="CiEnvironment.Detect"/>. Set with <c>--ci auto|none|azure|github</c>;
    /// <c>--ado</c> and <c>--no-ado</c> are kept as <c>--ci azure</c> and <c>--ci none</c>.
    /// </summary>
    public CiSystem? Ci { get; init; }

    /// <summary>Run targets that need confirmation (<see cref="TargetBuilder.RequireConfirmation"/>) without asking: <c>--yes</c> or <c>-y</c>.</summary>
    public bool Yes { get; init; }

    /// <summary>Overrides <see cref="Workflow.CiSummary"/> when set: <c>--no-ci-summary</c> forces false.</summary>
    public bool? CiSummary { get; init; }

    /// <summary>Overrides <see cref="Workflow.GroupOutput"/> when set: <c>--group-output</c> or <c>--no-group-output</c>.</summary>
    public bool? GroupOutput { get; init; }

    /// <summary>
    /// Values set from outside the workflow, which win over its own: <c>--set</c> and <c>--environment</c>,
    /// then each <c>--variables</c> file (a later file winning over an earlier one).
    /// </summary>
    public Dictionary<string, string> VariableOverrides { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The <c>--variables</c> files read into <see cref="VariableOverrides"/>, as full paths, in the order given.</summary>
    public IReadOnlyList<string> VariablesFiles { get; init; } = [];

    public static RunArguments Parse(string[] args) => Parse(args, parseOther: null);

    /// <param name="args">The arguments to parse.</param>
    /// <param name="parseOther">
    /// For a host with options of its own: given an argument this parser doesn't know, and a function
    /// that reads the value following it, returns true if it handled the argument. Unhandled ones are an error.
    /// </param>
    public static RunArguments Parse(string[] args, Func<string, Func<string>, bool>? parseOther)
    {
        string? workingDirectory = null;
        var targets = new List<string>();
        var skip = new List<string>();
        var noDependencies = false;
        string? hook = null;
        var hookArguments = new List<string>();
        var hookNotIn = new List<string>();
        string? affectedSince = null;
        var affected = false;
        bool? affectedUncommitted = null;
        string? affectedFiles = null;
        string? onlyStep = null;
        var verbose = false;
        bool? continueOnError = null;
        var dryRun = false;
        var force = false;
        int? maxParallel = null;
        string? reportPath = null;
        string? logFile = null;
        var list = false;
        var doctor = false;
        var json = false;
        var graph = false;
        var help = false;
        CiSystem? ci = null;
        bool? ciSummary = null;
        var yes = false;
        bool? groupOutput = null;
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var variablesFiles = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--target":
                    targets.Add(RequireValue(args, ref i, "--target"));
                    break;
                case "--skip":
                    skip.Add(RequireValue(args, ref i, "--skip"));
                    break;
                case "--no-deps":
                    noDependencies = true;
                    break;

                case "--affected-since":
                    affectedSince = RequireValue(args, ref i, "--affected-since");
                    break;

                case "--hook":
                    hook = RequireValue(args, ref i, "--hook");
                    break;

                case "--hook-arg":
                    hookArguments.Add(RequireValue(args, ref i, "--hook-arg"));
                    break;

                case "--hook-not-in":
                    hookNotIn.Add(RequireValue(args, ref i, "--hook-not-in"));
                    break;

                case "--affected":
                    affected = true;
                    break;

                case "--uncommitted":
                    affectedUncommitted = true;
                    break;

                case "--no-uncommitted":
                    affectedUncommitted = false;
                    break;

                case "--affected-files":
                    affectedFiles = RequireValue(args, ref i, "--affected-files");
                    break;

                case "--environment":
                    overrides["environment"] = RequireValue(args, ref i, "--environment");
                    break;

                case "--set":
                    var assignment = RequireValue(args, ref i, "--set");
                    var separatorIndex = assignment.IndexOf('=');
                    if (separatorIndex <= 0)
                    {
                        throw new LoomException($"--set expects 'key=value', got '{assignment}'.");
                    }

                    overrides[assignment[..separatorIndex]] = assignment[(separatorIndex + 1)..];
                    break;

                case "--variables":
                    variablesFiles.Add(Path.GetFullPath(RequireValue(args, ref i, "--variables")));
                    break;

                case "--step":
                    onlyStep = RequireValue(args, ref i, "--step");
                    break;

                case "--working-directory":
                    workingDirectory = RequireValue(args, ref i, "--working-directory");
                    break;

                case "--verbose":
                    verbose = true;
                    break;

                case "--continue-on-error":
                    continueOnError = true;
                    break;

                case "--fail-fast":
                    continueOnError = false;
                    break;

                case "--dry-run":
                    dryRun = true;
                    break;

                case "--force":
                    force = true;
                    break;

                case "--max-parallel":
                    var maxParallelText = RequireValue(args, ref i, "--max-parallel");
                    maxParallel = int.TryParse(maxParallelText, out var parsed) && parsed >= 1
                        ? parsed
                        : throw new LoomException($"--max-parallel expects a whole number of at least 1, got '{maxParallelText}'.");
                    break;

                case "--report":
                    reportPath = RequireValue(args, ref i, "--report");
                    break;

                case "--log-file":
                    logFile = RequireValue(args, ref i, "--log-file");
                    break;

                case "--list":
                    list = true;
                    break;

                case "--doctor":
                    doctor = true;
                    break;

                case "--json":
                    json = true;
                    break;

                case "--graph":
                    graph = true;
                    break;

                case "--help":
                case "-h":
                    help = true;
                    break;

                case "--yes":
                case "-y":
                    yes = true;
                    break;

                case "--group-output":
                    groupOutput = true;
                    break;

                case "--no-group-output":
                    groupOutput = false;
                    break;

                case "--no-ci-summary":
                    ciSummary = false;
                    break;

                case "--ci":
                    var ciName = RequireValue(args, ref i, "--ci");
                    ci = ciName.ToLowerInvariant() switch
                    {
                        "auto" => null,
                        "none" => CiSystem.None,
                        "azure" or "ado" or "azure-pipelines" => CiSystem.AzurePipelines,
                        "github" or "github-actions" => CiSystem.GitHubActions,
                        _ => throw new LoomException($"--ci expects auto, none, azure or github, got '{ciName}'."),
                    };
                    break;

                case "--ado":
                    ci = CiSystem.AzurePipelines;
                    break;

                case "--no-ado":
                    ci = CiSystem.None;
                    break;

                default:
                    var option = args[i];
                    if (parseOther is null || !parseOther(option, () => RequireValue(args, ref i, option)))
                    {
                        throw new LoomException($"Unexpected argument '{option}'.");
                    }

                    break;
            }
        }

        if (json && !list && !doctor && !dryRun)
        {
            throw new LoomException("--json only works with --list, --dry-run or --doctor.");
        }

        if (doctor && (list || dryRun || graph || hook is not null || onlyStep is not null || affected || affectedSince is not null || affectedFiles is not null))
        {
            throw new LoomException("--doctor can't be combined with --list, --graph, --dry-run, --hook, --step, or --affected and the like.");
        }

        if (graph && (list || dryRun))
        {
            throw new LoomException("--graph can't be combined with --list or --dry-run.");
        }

        var limits = (affected ? 1 : 0) + (affectedSince is null ? 0 : 1) + (affectedFiles is null ? 0 : 1);
        if (limits > 1)
        {
            throw new LoomException("--affected, --affected-since and --affected-files can't be combined; use one.");
        }

        if (hook is not null && (limits > 0 || targets.Count > 0 || list || graph))
        {
            throw new LoomException("--hook chooses the targets and files itself, so it can't be combined with --target, --affected and the like, --list or --graph.");
        }

        if (affectedUncommitted is not null && affectedSince is null && !affected)
        {
            throw new LoomException("--uncommitted and --no-uncommitted only work with --affected-since or --affected.");
        }

        if (limits > 0 && graph)
        {
            throw new LoomException("--graph can't show only what a change affects; use --list or --dry-run.");
        }

        // --set wins whatever the order on the command line; of the files, the later one wins.
        var fromFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in variablesFiles)
        {
            foreach (var (name, value) in VariablesFile.Load(file))
            {
                fromFiles[name] = value;
            }
        }

        foreach (var (name, value) in fromFiles)
        {
            overrides.TryAdd(name, value);
        }

        return new RunArguments
        {
            WorkingDirectory = workingDirectory is null ? null : Path.GetFullPath(workingDirectory),
            Targets = targets,
            Skip = skip,
            NoDependencies = noDependencies,
            Hook = hook,
            HookArguments = hookArguments,
            HookNotIn = hookNotIn,
            AffectedSince = affectedSince,
            Affected = affected,
            AffectedUncommitted = affectedUncommitted,
            AffectedFiles = affectedFiles is null || help ? null : ChangedFiles.ReadList(affectedFiles),
            OnlyStep = onlyStep,
            Verbose = verbose,
            ContinueOnError = continueOnError,
            DryRun = dryRun,
            Force = force,
            MaxParallel = maxParallel,
            ReportPath = reportPath is null ? null : Path.GetFullPath(reportPath),
            LogFile = logFile is null ? null : Path.GetFullPath(logFile),
            List = list,
            Doctor = doctor,
            Json = json,
            Graph = graph,
            Help = help,
            Ci = ci,
            CiSummary = ciSummary,
            Yes = yes,
            GroupOutput = groupOutput,
            VariableOverrides = overrides,
            VariablesFiles = variablesFiles,
        };
    }

    private static string RequireValue(string[] args, ref int index, string optionName)
    {
        if (index + 1 >= args.Length)
        {
            throw new LoomException($"Option '{optionName}' requires a value.");
        }

        index++;
        return args[index];
    }
}
