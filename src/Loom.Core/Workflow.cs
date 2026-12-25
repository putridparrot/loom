using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>
/// A code-first alternative to a <c>*.loom.json</c> project file: build a pipeline directly in C#,
/// using either the same built-in <see cref="ITask"/> implementations a JSON project file would
/// reference, or plain inline C# (file copies, custom logic, anything) as an ad-hoc step. Designed
/// to be the entire body of a .NET 10 file-based app, e.g.:
/// <code>
/// #:project ../src/Loom.Core/Loom.Core.csproj
/// #:project ../src/Loom.Tasks/Loom.Tasks.csproj
///
/// using Loom.Core;
/// using Loom.Tasks;
///
/// return await new Workflow("MyApp")
///     .WithVariable("environment", "dev")
///     .Target("transform", t =&gt; t.Step("Switch appsettings", new TransformConfigTask(), s =&gt; s
///         .Input("source", "appsettings.json")
///         .Input("overlay", "appsettings.$(environment).json")))
///     .Target("build", t =&gt; t.Step("Build", new DotNetBuildTask(), s =&gt; s.Input("project", "MyApp.csproj")))
///     .Target("test", t =&gt; t.DependsOn("build").Step("Test", new DotNetTestTask(), s =&gt; s.Input("project", "MyApp.Tests.csproj")))
///     .Target("all", t =&gt; t.DependsOn("transform", "test"))
///     .DefaultTarget("all")
///     .RunAsync(args);
/// </code>
/// Run with <c>dotnet run workflow.loom.cs -- --target build</c> to build on its own, or with no
/// <c>--target</c> to run the default target — here, "all", which pulls in "transform" and "test"
/// (which in turn pulls in "build") without running "build" twice. Targets with no dependency
/// relationship between them - "transform" and "build" here - run concurrently automatically.
/// </summary>
public sealed partial class Workflow(string name)
{
    internal const string DefaultTargetName = "default";

    /// <summary>The conventional exit code for a process stopped by Ctrl+C (128 + SIGINT).</summary>
    internal const int CancelledExitCode = 130;

    /// <summary>How the workflow's own finally steps appear in failures and the summary; brackets keep it apart from target names.</summary>
    internal const string FinallyLabel = "(finally)";

    private readonly Dictionary<string, TargetBuilder> _targets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The targets as defined, by name, for tests to look at.</summary>
    internal IReadOnlyDictionary<string, TargetBuilder> Targets => _targets;
    private readonly Dictionary<string, string> _variables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _secretKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WorkflowParameter> _parameters = [];
    private readonly List<StepDefinition> _finallySteps = [];
    private readonly List<string> _ciExports = [];
    private int? _maxParallel;
    private string? _userSecretsFile;
    private string? _defaultTargetName;
    private bool _continueOnError;
    private bool _ciSummary = true;
    private bool _groupOutput;
    private IProcessRunner _processes = SystemProcessRunner.Instance;

    public string Name { get; } = name;

    /// <summary>Where targets that need confirmation ask; a test replaces the console.</summary>
    internal IConfirmationPrompt ConfirmationPrompt { get; set; } = ConsoleConfirmationPrompt.Instance;

    /// <summary>
    /// Starts the run's processes with <paramref name="processes"/> instead of real ones, so a test can
    /// run a whole workflow and check the commands its steps would run. See <see cref="WorkflowContext.Processes"/>.
    /// </summary>
    public Workflow WithProcessRunner(IProcessRunner processes)
    {
        ArgumentNullException.ThrowIfNull(processes);
        _processes = processes;
        return this;
    }

    public Workflow WithVariable(string key, string value)
    {
        RejectParameterName(key);
        _variables[key] = value;
        return this;
    }

    /// <summary>Like <see cref="WithVariable"/>, but the resolved value is redacted (replaced with <c>***</c>) everywhere Loom logs, including subprocess output a task streams through.</summary>
    public Workflow WithSecret(string key, string value)
    {
        RejectParameterName(key);
        _variables[key] = value;
        _secretKeys.Add(key);
        return this;
    }

    /// <summary>
    /// Declares a secret that has no value yet, because a step produces it (e.g. <c>exec</c>'s
    /// <c>captureStdoutAs</c>) or it must be given with <c>--set</c>. Redacted from the moment it is set.
    /// </summary>
    public Workflow WithSecret(string key)
    {
        _secretKeys.Add(key);
        return this;
    }

    /// <summary>
    /// Reads values from .NET user secrets: the <c>secrets.json</c> that
    /// <c>dotnet user-secrets set &lt;name&gt; &lt;value&gt; --id &lt;id&gt;</c> writes, kept in your user profile
    /// rather than the repository. Each value is used as if given with <c>--set</c>, but <c>--set</c>,
    /// <c>--variables</c> and the environment's variables file win over it, and it wins over a parameter's environment variable and default. Every
    /// value read this way is redacted wherever Loom logs. A missing file is fine: nobody has set any yet.
    /// </summary>
    /// <param name="id">The user secrets id, e.g. a GUID; any name made of letters, digits, '-', '_' and '.' will do.</param>
    public Workflow WithUserSecrets(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') || id.Trim('.').Length == 0)
        {
            throw new LoomException($"'{id}' isn't a valid user secrets id; use letters, digits, '-', '_' and '.', e.g. a GUID.");
        }

        _userSecretsFile = UserSecretsPath(id);
        return this;
    }

    /// <summary>Reads user secrets from <paramref name="path"/> instead of the user profile, for tests.</summary>
    internal Workflow WithUserSecretsFile(string path)
    {
        _userSecretsFile = path;
        return this;
    }

    /// <summary>Where <c>dotnet user-secrets</c> keeps the secrets for <paramref name="id"/>, as .NET configuration looks for them.</summary>
    internal static string UserSecretsPath(string id)
    {
        var appData = Environment.GetEnvironmentVariable("APPDATA");
        if (!string.IsNullOrEmpty(appData))
        {
            return Path.Combine(appData, "Microsoft", "UserSecrets", id, "secrets.json");
        }

        var home = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrEmpty(home))
        {
            return Path.Combine(home, ".microsoft", "usersecrets", id, "secrets.json");
        }

        var fallback = Environment.GetEnvironmentVariable("DOTNET_USER_SECRETS_FALLBACK_DIR");
        return !string.IsNullOrEmpty(fallback)
            ? Path.Combine(fallback, id, "secrets.json")
            : throw new LoomException("Can't find where user secrets are kept: neither APPDATA nor HOME is set.");
    }

    /// <summary>
    /// The run's environment, as <c>$(environment)</c> will be: <c>--environment</c>, <c>--set</c> or a
    /// <c>--variables</c> file, else the workflow's own <c>environment</c> variable, else a parameter
    /// named <c>environment</c>, from its environment variable or default. Null when there is none,
    /// or when it is a template such as <c>$(region)-dev</c>, which isn't resolved this early.
    /// </summary>
    private string? EnvironmentName(RunArguments options)
    {
        if (options.VariableOverrides.TryGetValue("environment", out var given))
        {
            return given;
        }

        if (_variables.TryGetValue("environment", out var own))
        {
            return own.Contains("$(", StringComparison.Ordinal) ? null : own;
        }

        var parameter = _parameters.FirstOrDefault(p => string.Equals(p.Name, "environment", StringComparison.OrdinalIgnoreCase));
        return parameter is null
            ? null
            : (parameter.FromEnvironment is { } name ? Environment.GetEnvironmentVariable(name) : null) is { Length: > 0 } fromEnvironment
                ? fromEnvironment
                : parameter.DefaultValue;
    }

    /// <summary>
    /// Reads the environment's variables file, <c>loom.&lt;environment&gt;.json</c> or
    /// <c>loom.&lt;environment&gt;.env</c> in the working directory, into the run's overrides, under
    /// <c>--set</c> and <c>--variables</c>, which are already there. Returns the file read and how
    /// many values it had, for the log, or null when there was none.
    /// </summary>
    private (RunArguments Options, string? File, int Count) WithEnvironmentFileValues(RunArguments options)
    {
        var environment = EnvironmentName(options);

        // Only a plain name can be part of a file name; anything else, such as "eu/west", loads nothing.
        if (string.IsNullOrEmpty(environment)
            || !environment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            || environment.Trim('.').Length == 0)
        {
            return (options, null, 0);
        }

        var directory = options.WorkingDirectory ?? Directory.GetCurrentDirectory();
        var found = new[] { $"loom.{environment}.json", $"loom.{environment}.env" }
            .Select(name => Path.Combine(directory, name))
            .Where(File.Exists)
            .ToList();

        if (found.Count == 0)
        {
            return (options, null, 0);
        }

        if (found.Count > 1)
        {
            throw new LoomException(
                $"Both '{Path.GetFileName(found[0])}' and '{Path.GetFileName(found[1])}' are there for the '{environment}' environment; keep one.");
        }

        var values = VariablesFile.Load(found[0]);
        var overrides = new Dictionary<string, string>(options.VariableOverrides, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            overrides.TryAdd(name, value);
        }

        return (options with { VariableOverrides = overrides }, found[0], values.Count);
    }

    /// <summary>
    /// Adds the user secrets under <paramref name="options"/>' own values, and their names to <paramref name="secretKeys"/>.
    /// </summary>
    private RunArguments WithUserSecretValues(RunArguments options, HashSet<string> secretKeys)
    {
        if (_userSecretsFile is null || !File.Exists(_userSecretsFile))
        {
            return options;
        }

        string text;
        try
        {
            text = File.ReadAllText(_userSecretsFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LoomException($"Can't read the user secrets '{_userSecretsFile}': {ex.Message}");
        }

        var values = VariablesFile.ParseJson(text, $"the user secrets '{_userSecretsFile}'");
        if (values.Count == 0)
        {
            return options;
        }

        var overrides = new Dictionary<string, string>(options.VariableOverrides, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            secretKeys.Add(name);
            overrides.TryAdd(name, value);
        }

        return options with { VariableOverrides = overrides };
    }

    /// <summary>
    /// Declares a value the run needs, used like a variable: <c>$(name)</c>. It is set with
    /// <c>--set name=value</c>, else read from the environment variable <paramref name="fromEnvironment"/>
    /// (an empty one counts as unset), else given <paramref name="defaultValue"/>. With no default it is
    /// required: every missing one is reported before anything runs, and the run fails.
    /// </summary>
    /// <param name="name">The parameter's name; it can't also be a variable's.</param>
    /// <param name="description">Shown by <c>--list</c> and <c>--help</c>, and when the parameter is missing.</param>
    /// <param name="fromEnvironment">An environment variable to read the value from, e.g. <c>NUGET_API_KEY</c>.</param>
    /// <param name="secret">Redact the value wherever Loom logs, as <see cref="WithSecret(string)"/> does.</param>
    /// <param name="defaultValue">The value when it isn't set any other way. Omit to make the parameter required.</param>
    public Workflow WithParameter(string name, string? description = null, string? fromEnvironment = null, bool secret = false, string? defaultValue = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new LoomException("A parameter needs a name.");
        }

        if (_variables.ContainsKey(name))
        {
            throw new LoomException($"'{name}' is already a variable, so it can't also be a parameter.");
        }

        RejectParameterName(name);

        _parameters.Add(new WorkflowParameter(name, description, string.IsNullOrWhiteSpace(fromEnvironment) ? null : fromEnvironment, secret, defaultValue));
        if (secret)
        {
            _secretKeys.Add(name);
        }

        return this;
    }

    /// <summary>
    /// Steps that run after everything else, whatever happened: after a success, a failure or
    /// Ctrl+C. They run in order, each even if one before it failed; a failure among them fails the
    /// run. Use them to stop containers, remove temporary files and the like. <c>--step</c> doesn't
    /// filter them. For steps that belong to one target, use <see cref="TargetBuilder.Finally"/>.
    /// </summary>
    public Workflow Finally(Action<TargetBuilder> configure)
    {
        var builder = TargetBuilder.ForFinally(FinallyLabel);
        configure(builder);
        _finallySteps.AddRange(builder.Steps);
        return this;
    }

    /// <summary>
    /// At the end of the run, passes these variables on to later steps of the CI pipeline: a step
    /// output in GitHub Actions (<c>steps.&lt;id&gt;.outputs.&lt;name&gt;</c>), and a variable in Azure Pipelines
    /// (<c>$(name)</c> in the same job, and an output variable for other jobs). A secret stays masked.
    /// Outside CI, nothing happens. A variable that isn't set by then is skipped with a warning.
    /// </summary>
    public Workflow ExportToCi(params string[] names)
    {
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            {
                throw new LoomException($"'{name}' can't be exported to CI: use letters, digits, '_', '-' and '.' only.");
            }

            if (!_ciExports.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                _ciExports.Add(name);
            }
        }

        return this;
    }

    /// <summary>Which target to run when <c>--target</c> isn't passed on the command line. Defaults to the only target, if there's just one.</summary>
    public Workflow DefaultTarget(string targetName)
    {
        _defaultTargetName = targetName;
        return this;
    }

    /// <summary>
    /// When a step fails, run everything else that doesn't (directly or transitively) depend on
    /// its target, instead of stopping immediately, and report every failure together at the end.
    /// Overridable per run with <c>--continue-on-error</c> / <c>--fail-fast</c>.
    /// </summary>
    public Workflow ContinueOnError(bool continueOnError = true)
    {
        _continueOnError = continueOnError;
        return this;
    }

    /// <summary>
    /// Whether to add a table of the run's targets, each one's result and time, and the steps that
    /// failed, to the CI run's summary page when the run finishes: the job summary in GitHub Actions,
    /// the Extensions tab in Azure Pipelines. On by default; <c>--no-ci-summary</c> turns it off for a run.
    /// </summary>
    public Workflow CiSummary(bool enabled = true)
    {
        _ciSummary = enabled;
        return this;
    }

    /// <summary>
    /// Whether to hold each target's log lines while it runs and print them as one block when it
    /// finishes, so targets running side by side don't interleave; in CI each block is a log group
    /// named after the target. Lines are then seen when a target finishes rather than as they
    /// happen, so it only takes effect when two targets could run at once. Off by default;
    /// <c>--group-output</c> and <c>--no-group-output</c> choose for a run.
    /// </summary>
    public Workflow GroupOutput(bool enabled = true)
    {
        _groupOutput = enabled;
        return this;
    }

    /// <summary>
    /// At most this many steps run at once, across all targets and within <see cref="TargetBuilder.Parallel"/>
    /// targets. Unlimited by default. Overridable per run with <c>--max-parallel</c>.
    /// </summary>
    public Workflow MaxParallel(int maxParallel)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallel, 1);
        _maxParallel = maxParallel;
        return this;
    }

    /// <summary>Sets a run condition on the implicit "default" target - see <see cref="TargetBuilder.When"/>.</summary>
    public Workflow When(Func<WorkflowContext, bool> condition)
    {
        GetOrAddDefaultTarget().When(condition);
        return this;
    }

    /// <summary>Groups a set of steps under a named target that can depend on other targets and be run on its own via <c>--target</c>.</summary>
    public Workflow Target(string targetName, Action<TargetBuilder> configure)
    {
        if (_targets.ContainsKey(targetName))
        {
            throw new LoomException($"Target '{targetName}' is already defined.");
        }

        var builder = new TargetBuilder(targetName);
        configure(builder);
        _targets[targetName] = builder;
        return this;
    }

    /// <summary>
    /// Adds a target for every combination of <paramref name="axes"/>' values, each named after the
    /// matrix and its values in axis order (<c>test-net8.0-linux</c>), and a target named
    /// <paramref name="name"/> that depends on them all. <paramref name="configure"/> builds each
    /// one, given its <see cref="MatrixCell"/>, so its steps can use the cell's values:
    /// <code>
    /// .Matrix("test",
    ///     m =&gt; m.Axis("framework", "net8.0", "net10.0").Axis("configuration", "Debug", "Release"),
    ///     (t, cell) =&gt; t.Step($"Test {cell["framework"]}", new DotNetTestTask { Framework = cell["framework"], Configuration = cell["configuration"] }))
    /// </code>
    /// The combinations don't depend on each other, so they run at the same time.
    /// </summary>
    public Workflow Matrix(string name, Action<MatrixBuilder> axes, Action<TargetBuilder, MatrixCell> configure)
    {
        var matrix = new MatrixBuilder();
        axes(matrix);
        var cells = matrix.Cells(name);

        var cellNames = new List<string>();
        foreach (var cell in cells)
        {
            var cellName = $"{name}-{cell.Suffix}";
            Target(cellName, t =>
            {
                t.Description($"{name} with {cell}");
                configure(t, cell);
            });
            cellNames.Add(cellName);
        }

        return Target(name, t => t
            .Description($"Every combination of {name} ({cells.Count})")
            .DependsOn([.. cellNames]));
    }

    /// <summary>Shorthand for a workflow with no named targets: adds directly to an implicit "default" target.</summary>
    public Workflow Step(string displayName, ITask task, Action<StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        GetOrAddDefaultTarget().Step(displayName, task, configure, retries, timeout, retryDelay, when, continueOnError);
        return this;
    }

    /// <summary>Adds an ad-hoc step backed by inline C# instead of a dedicated <see cref="ITask"/> class.</summary>
    public Workflow Step(string displayName, Func<StepContext, CancellationToken, Task> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        GetOrAddDefaultTarget().Step(displayName, action, retries, timeout, retryDelay, when, continueOnError);
        return this;
    }

    /// <summary>Adds an ad-hoc synchronous step, e.g. a one-line <c>File.Copy</c>.</summary>
    public Workflow Step(string displayName, Action<StepContext> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        GetOrAddDefaultTarget().Step(displayName, action, retries, timeout, retryDelay, when, continueOnError);
        return this;
    }

    /// <summary>Adds one step per item in <paramref name="items"/> to the implicit "default" target - see <see cref="TargetBuilder.ForEach{T}(IEnumerable{T}, Func{T, string}, ITask, Action{T, StepInputs}?, int, TimeSpan?, TimeSpan?, Func{WorkflowContext, bool}?, bool)"/>.</summary>
    public Workflow ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, ITask task, Action<T, StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        GetOrAddDefaultTarget().ForEach(items, displayName, task, configure, retries, timeout, retryDelay, when, continueOnError);
        return this;
    }

    /// <summary>Adds one step per item, each with its own task, to the implicit "default" target - see <see cref="TargetBuilder.ForEach{T}(IEnumerable{T}, Func{T, string}, Func{T, ITask}, Action{T, StepInputs}?, int, TimeSpan?, TimeSpan?, Func{WorkflowContext, bool}?, bool)"/>.</summary>
    public Workflow ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Func<T, ITask> task, Action<T, StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        GetOrAddDefaultTarget().ForEach(items, displayName, task, configure, retries, timeout, retryDelay, when, continueOnError);
        return this;
    }

    /// <summary>Adds one ad-hoc inline step per item in <paramref name="items"/> to the implicit "default" target.</summary>
    public Workflow ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Func<T, StepContext, CancellationToken, Task> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        GetOrAddDefaultTarget().ForEach(items, displayName, action, retries, timeout, retryDelay, when, continueOnError);
        return this;
    }

    /// <summary>Adds one ad-hoc synchronous inline step per item in <paramref name="items"/> to the implicit "default" target.</summary>
    public Workflow ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Action<T, StepContext> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        GetOrAddDefaultTarget().ForEach(items, displayName, action, retries, timeout, retryDelay, when, continueOnError);
        return this;
    }

    /// <summary>
    /// Parses <paramref name="args"/> (<c>--target</c>, <c>--environment</c>, <c>--set</c>, <c>--step</c>,
    /// <c>--working-directory</c>, <c>--verbose</c>, <c>--continue-on-error</c>/<c>--fail-fast</c>,
    /// <c>--dry-run</c>, <c>--list</c>, <c>--help</c>, <c>--ado</c>/<c>--no-ado</c>), resolves the requested target's dependencies
    /// into concurrent waves, runs every step, and returns a process exit code — 0 on success, 1 if
    /// every failure was a recognized <see cref="LoomException"/> (including an unknown/ambiguous
    /// target or a dependency cycle), 2 if anything unexpected failed, 130 if the run was cancelled.
    /// </summary>
    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        RunArguments options;
        try
        {
            options = RunArguments.Parse(args);
        }
        catch (LoomException ex)
        {
            Console.Error.WriteLine($"loom: {ex.Message}");
            return 1;
        }

        return await RunAsync(options, logger: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs with options already parsed, returning the same exit codes as <see cref="RunAsync(string[], CancellationToken)"/>.
    /// Logs to the console unless given <paramref name="logger"/>; either way, secrets are redacted.
    /// </summary>
    public async Task<int> RunAsync(RunArguments options, ILogger? logger, CancellationToken cancellationToken = default)
    {
        if (options.Help)
        {
            PrintHelp();
            return 0;
        }

        if (options.Doctor)
        {
            return await RunDoctorAsync(options, cancellationToken).ConfigureAwait(false);
        }

        if (options.Hook is not null)
        {
            return await RunHookAsync(options, logger, cancellationToken).ConfigureAwait(false);
        }

        // With --affected and the like, the list needs the variables first; see below.
        if (options.List && !RunsOnlyAffected(options))
        {
            if (options.Json)
            {
                Console.Out.Write(ListJson());
            }
            else
            {
                PrintList();
            }

            return 0;
        }

        if (options.Graph)
        {
            try
            {
                Console.Out.Write(Graph(options));
                return 0;
            }
            catch (LoomException ex)
            {
                Console.Error.WriteLine($"loom: {ex.Message}");
                return 1;
            }
        }

        List<List<string>> waves;
        var secretKeys = new HashSet<string>(_secretKeys, StringComparer.OrdinalIgnoreCase);
        string? environmentFile;
        int environmentFileCount;
        try
        {
            RejectUnknownRequiredParameters();
            waves = ResolveWaves(options);

            // The environment's file first, so it wins over user secrets; --set and --variables win over both.
            (options, environmentFile, environmentFileCount) = WithEnvironmentFileValues(options);
            options = WithUserSecretValues(options, secretKeys);
        }
        catch (LoomException ex)
        {
            Console.Error.WriteLine($"loom: {ex.Message}");
            return 1;
        }

        if (options.OnlyStep is not null && !waves.SelectMany(wave => wave).Any(HasMatchingStep))
        {
            Console.Error.WriteLine($"loom: No step matches '{options.OnlyStep}'.");
            return 1;
        }

        var variables = MergeVariables(_variables, options.VariableOverrides);

        // Values written in the workflow may use $(other); values from --set and the environment are used as given.
        var templated = _variables.Keys.Where(key => !options.VariableOverrides.ContainsKey(key)).ToList();

        // The whole plan, for the summary; with --affected-since or --affected-files only part of it runs.
        var plan = waves.SelectMany(wave => wave).ToList();
        AffectedPlan? affected;
        try
        {
            affected = await ResolveAffectedAsync(options, variables, templated, cancellationToken).ConfigureAwait(false);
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

        if (affected is not null)
        {
            waves = ResolveWaves(options, affected.Running);
            if (options.List)
            {
                foreach (var warning in affected.Warnings)
                {
                    Console.Error.WriteLine($"loom: {warning}");
                }

                var listed = affected with { Running = waves.SelectMany(wave => wave).ToHashSet(StringComparer.OrdinalIgnoreCase) };
                if (options.Json)
                {
                    Console.Out.Write(ListJson(listed, new SecretRedactor(secretKeys, variables)));
                }
                else
                {
                    PrintList(listed);
                }

                return 0;
            }
        }

        var missing = ResolveParameters(options, variables, waves.SelectMany(wave => wave).ToHashSet(StringComparer.OrdinalIgnoreCase), templated);
        if (missing.Count > 0)
        {
            Console.Error.WriteLine("loom: Missing required parameters; set each with --set <name>=<value>:");
            foreach (var (parameter, neededBy) in missing)
            {
                Console.Error.WriteLine($"  {parameter.Name}{DescribeMissing(parameter, neededBy)}");
            }

            return 1;
        }

        try
        {
            VariableExpander.ResolveReferences(variables, templated);
        }
        catch (LoomException ex)
        {
            Console.Error.WriteLine($"loom: {ex.Message}");
            return 1;
        }

        var redactor = new SecretRedactor(secretKeys, variables);

        if (options.DryRun)
        {
            return PrintDryRun(options, waves, variables, redactor, environmentFile is null ? null : $"{Path.GetFileName(environmentFile)} ({environmentFileCount} variable(s))", plan, affected) ? 0 : 1;
        }

        // Before anything runs, so declining leaves nothing half done.
        var toConfirm = waves.SelectMany(wave => wave).Where(name => _targets[name].ConfirmationMessage is not null).ToList();
        if (!options.Yes && Confirm(toConfirm, variables, redactor) is { } notConfirmed)
        {
            return notConfirmed;
        }

        // The file gets everything, debug included, whatever the console shows; both are redacted.
        FileLineLogger? logFile;
        try
        {
            logFile = options.LogFile is { } logFilePath ? FileLineLogger.Create(logFilePath) : null;
        }
        catch (LoomException ex)
        {
            Console.Error.WriteLine($"loom: {ex.Message}");
            return 1;
        }

        using var logFileScope = logFile;
        logger ??= new ConsoleLineLogger(options.Verbose ? LogLevel.Debug : LogLevel.Information);
        logger = new RedactingLogger(logFile is null ? logger : new TeeLogger(logger, logFile), redactor);

        if (environmentFile is not null)
        {
            logger.LogInformation(
                "Read {Count} variable(s) for the '{Environment}' environment from {File}.",
                environmentFileCount,
                variables.TryGetValue("environment", out var environmentName) ? environmentName : "",
                Path.GetFileName(environmentFile));
        }

        await WarnOfHooksNotInstalledAsync(options, logger, cancellationToken).ConfigureAwait(false);

        if (affected is not null)
        {
            logger.LogInformation(
                "{Workflow}{Files} changed file(s) {Source}: running {Running} of {Total} target(s).",
                options.InHook ? $"{Name}: " : "",
                affected.Changes.Files.Count,
                affected.Changes.Source,
                plan.Count(affected.Running.Contains),
                plan.Count);
            foreach (var warning in affected.Warnings)
            {
                logger.LogWarning("{Warning}", warning);
            }

            foreach (var file in affected.Changes.Files)
            {
                logger.LogDebug("Changed: {File}", file);
            }
        }

        if (options.Yes)
        {
            foreach (var name in toConfirm)
            {
                logger.LogInformation("Target '{Target}' needs confirmation: --yes confirmed it.", _targets[name].Name);
            }
        }

        var ci = CiReporter.For(options.Ci ?? CiEnvironment.Detect());

        // Holding lines back only pays when two targets could run at once; otherwise they stream.
        var held = options.Brief || ((options.GroupOutput ?? _groupOutput) && waves.Any(wave => wave.Count > 1)) ? new HeldOutput(logger, ci) : null;
        if (held is not null)
        {
            logger = options.Brief ? new WarningsLogger(held.Live) : held.Live;
        }

        var workflowContext = new WorkflowContext
        {
            WorkingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory(),
            Logger = logger,
            VariableOverrides = options.VariableOverrides,
            Variables = variables,
            Redactor = redactor,
            Ci = ci,
            Processes = _processes,
        };

        var continueOnError = options.ContinueOnError ?? _continueOnError;

        // Labels are only worth their width when two targets could run at the same time.
        var labelTargets = waves.Any(wave => wave.Count > 1);
        using var slots = (options.MaxParallel ?? _maxParallel) is { } maxParallel ? new SemaphoreSlim(maxParallel, maxParallel) : null;
        var startedAt = DateTimeOffset.UtcNow;
        var runClock = Stopwatch.StartNew();
        var stepRecords = new List<StepRecord>();
        var stepGroups = new CiStepGroups(ci);

        // Read only if an incremental target runs; a problem reading it is a warning, not a failure.
        var incremental = new Lazy<IncrementalState>(() =>
        {
            var state = new IncrementalState(workflowContext.WorkingDirectory);
            state.EnsureLoaded();
            if (state.LoadWarning is { } warning)
            {
                logger.LogWarning("{Warning}", warning);
            }

            return state;
        });

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // A first Ctrl+C asks the run to stop; a second falls through to the default handler,
        // which terminates the process even if a step is ignoring its cancellation token.
        var interrupted = false;
        ConsoleCancelEventHandler onCancelKeyPress = (_, e) =>
        {
            if (!cancellation.IsCancellationRequested)
            {
                e.Cancel = true;
                interrupted = true;
                cancellation.Cancel();
            }
        };

        var failures = new List<StepFailure>();
        var failedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failuresLock = new object();
        var runs = new Dictionary<string, Task<bool>>(StringComparer.OrdinalIgnoreCase);

        // One gate for each shared resource a target in the run names with Exclusive.
        var resourceGates = waves.SelectMany(wave => wave)
            .SelectMany(name => _targets[name].ExclusiveResources)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(resource => resource, _ => new ExclusiveGate(), StringComparer.OrdinalIgnoreCase);
        var outcomes = new ConcurrentDictionary<string, TargetOutcome>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in plan.Where(name => affected?.Running.Contains(name) == false))
        {
            outcomes[name] = new TargetOutcome(TargetStatus.NotAffected, null);
        }

        TargetOutcome? finallyOutcome = null;

        Console.CancelKeyPress += onCancelKeyPress;
        try
        {
            try
            {
                // Dependencies are always in an earlier wave, so their runs are already in the dictionary.
                // Each target waits only for those, not for the rest of the wave. Task.Run keeps a
                // target whose steps block synchronously from holding up its siblings.
                // A dependency left out of the plan (--skip, --no-deps) counts as done.
                foreach (var targetName in waves.SelectMany(wave => wave))
                {
                    var dependencies = _targets[targetName].Dependencies.Where(runs.ContainsKey).Select(dependency => runs[dependency]).ToList();
                    runs[targetName] = Task.Run(() => RunAfterDependenciesAsync(targetName, dependencies), CancellationToken.None);
                }

                await Task.WhenAll(runs.Values).ConfigureAwait(false);
            }
            finally
            {
                // The workflow's own finally steps run whatever happened, including after a failure or Ctrl+C.
                if (_finallySteps.Count > 0)
                {
                    var stopwatch = Stopwatch.StartNew();
                    var ok = await RunTeardownAsync(FinallyLabel, _finallySteps).ConfigureAwait(false);
                    finallyOutcome = new TargetOutcome(ok ? TargetStatus.Succeeded : TargetStatus.Failed, stopwatch.Elapsed);
                }
            }
        }
        finally
        {
            Console.CancelKeyPress -= onCancelKeyPress;
        }

        // Whatever is set by now, including after a failure, so a later CI step can still report it.
        foreach (var name in _ciExports)
        {
            if (!variables.TryGetValue(name, out var value))
            {
                logger.LogWarning("Not exported to CI: '{Name}' isn't set.", name);
            }
            else if (ci.SetOutput(name, value, redactor.IsSecret(name)))
            {
                logger.LogInformation("Exported '{Name}' to the CI pipeline.", name);
            }
            else
            {
                logger.LogDebug("Not exported: '{Name}' (no CI pipeline to export to).", name);
            }
        }

        if (options.Skip.Count > 0)
        {
            logger.LogInformation("Left out with --skip: {Targets}", string.Join(", ", options.Skip));
        }

        LogSummary(logger, plan, outcomes, finallyOutcome);

        var allowedFailures = stepRecords.Where(record => record.Status == "failed-allowed").ToList();
        if (allowedFailures.Count > 0)
        {
            logger.LogWarning("{Count} step(s) failed but were allowed to:", allowedFailures.Count);
            foreach (var record in allowedFailures)
            {
                logger.LogWarning(" - [{Target}] {Step}: {Message}", record.Target, record.Step, record.Error);
            }
        }

        int exitCode;

        // Checked before failures: Ctrl+C reaches child processes too, so a step may fail with
        // its child's exit code before it notices the cancellation itself.
        if (interrupted || cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Workflow was cancelled before it completed.");
            exitCode = CancelledExitCode;
        }
        else if (failures.Count > 0)
        {
            logger.LogError("{Count} step(s) failed:", failures.Count);
            foreach (var failure in failures)
            {
                logger.LogError(" - [{Target}] {Step}: {Message}", failure.Target, failure.Step, failure.Error.Message);
            }

            exitCode = failures.Any(f => f.Error is not LoomException) ? 2 : 1;
        }
        else
        {
            logger.LogInformation("Workflow completed successfully.");
            exitCode = 0;
        }

        // The run's own table goes last, under whatever its steps added; then, in Azure Pipelines,
        // the summary is uploaded.
        if ((options.CiSummary ?? _ciSummary) && plan.Count > 0)
        {
            var markdown = RunSummaryMarkdown(
                RequestedTargets(options), plan, outcomes, finallyOutcome, failures, allowedFailures, exitCode, runClock.Elapsed);
            if (ci.AppendSummary(redactor.Redact(markdown)))
            {
                logger.LogDebug("Added the run's summary to the CI run's summary page.");
            }
        }

        ci.FinishRun();

        if (options.ReportPath is { } reportPath)
        {
            try
            {
                var report = new RunReport(
                    Name, string.Join(", ", RequestedTargets(options)), exitCode, startedAt, runClock.Elapsed,
                    plan.Select(name => (name, outcomes.TryGetValue(name, out var outcome) ? outcome : new TargetOutcome(TargetStatus.Cancelled, null))).ToList(),
                    finallyOutcome, stepRecords, failures);
                report.Write(reportPath, redactor);
                logger.LogInformation("Wrote the run report to '{Path}'.", reportPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A run whose report a CI job relies on shouldn't look like a success without it.
                logger.LogError("Couldn't write the run report to '{Path}': {Message}", reportPath, ex.Message);
                exitCode = exitCode == 0 ? 1 : exitCode;
            }
        }

        return exitCode;

        bool HasMatchingStep(string targetName) => _targets[targetName].Steps.Any(step => StepMatches(step, options.OnlyStep!));

        async Task<bool> RunAfterDependenciesAsync(string targetName, List<Task<bool>> dependencies)
        {
            var results = await Task.WhenAll(dependencies).ConfigureAwait(false);

            if (cancellation.IsCancellationRequested)
            {
                outcomes[targetName] = new TargetOutcome(TargetStatus.Cancelled, null);
                return false;
            }

            if (results.Contains(false))
            {
                logger.LogWarning("Skipping target '{Target}': a dependency failed.", targetName);
                ci.Warning(redactor.Redact($"Skipping target '{targetName}': a dependency failed."));

                outcomes[targetName] = new TargetOutcome(TargetStatus.SkippedDependencyFailed, null);
                return false;
            }

            // Its exclusive resources, one at a time in a fixed order, so two targets can never each
            // hold one the other is waiting for. Waiting holds no --max-parallel slot, and the
            // target's time starts once it has them.
            var heldResources = new List<string>();
            try
            {
                foreach (var resource in _targets[targetName].ExclusiveResources.Order(StringComparer.OrdinalIgnoreCase))
                {
                    await resourceGates[resource].EnterAsync(
                        targetName,
                        holder => logger.LogInformation(
                            "Target '{Target}' is waiting for '{Resource}', which '{Holder}' is using.",
                            targetName,
                            resource,
                            holder),
                        cancellation.Token).ConfigureAwait(false);
                    heldResources.Add(resource);
                }
            }
            catch (OperationCanceledException)
            {
                ReleaseResources(heldResources);
                outcomes[targetName] = new TargetOutcome(TargetStatus.Cancelled, null);
                return false;
            }

            try
            {
                var stopwatch = Stopwatch.StartNew();
                var status = await RunTargetAsync(targetName).ConfigureAwait(false);
                outcomes[targetName] = new TargetOutcome(status, status is TargetStatus.SkippedCondition or TargetStatus.UpToDate ? null : stopwatch.Elapsed);

                // A target skipped by its condition isn't a failure: what depends on it still runs.
                return status is TargetStatus.Succeeded or TargetStatus.SkippedCondition or TargetStatus.UpToDate;
            }
            finally
            {
                ReleaseResources(heldResources);

                // Its lines as one block, now that it's finished (with --group-output).
                if (options.Brief)
                {
                    // A target that was skipped, or only groups others, has nothing to say.
                    var outcome = outcomes[targetName];
                    held!.Release(targetName, print: outcome.Status == TargetStatus.Failed);
                    if (outcome.Duration is not null && _targets[targetName].Steps.Count > 0)
                    {
                        held.Live.LogInformation("{Target}  {Status}", targetName, DescribeOutcome(outcome));
                    }
                }
                else
                {
                    held?.Release(targetName);
                }
            }
        }

        void ReleaseResources(List<string> resources)
        {
            foreach (var resource in resources)
            {
                resourceGates[resource].Exit();
            }
        }

        async Task<TargetStatus> RunTargetAsync(string targetName)
        {
            var target = _targets[targetName];

            try
            {
                if (target.Condition is not null && !target.Condition(workflowContext))
                {
                    TargetLogger(targetName).LogInformation("Skipping target '{Target}': condition not met.", targetName);
                    return TargetStatus.SkippedCondition;
                }
            }
            catch (Exception ex)
            {
                RecordFailure(targetName, "condition", ex);
                return TargetStatus.Failed;
            }

            var steps = target.Steps.Where(step => options.OnlyStep is null || StepMatches(step, options.OnlyStep)).ToList();

            // --step runs part of a target, which says nothing about the whole, so it skips the check
            // and records nothing. --force skips the check but still records a successful run.
            string? fingerprint = null;

            // Nor does running it on a hook's files alone.
            var partOfFiles = affected?.HookFiles is not null && steps.Any(HookFileList.IsUsedBy);
            if (target.IncrementalSpec is { } spec && options.OnlyStep is null && !partOfFiles)
            {
                try
                {
                    fingerprint = incremental.Value.Fingerprint(spec, target.Steps.Concat(target.FinallySteps), variables);
                    if (!options.Force && incremental.Value.IsUpToDate(targetName, fingerprint, spec, variables))
                    {
                        TargetLogger(targetName).LogInformation("Skipping target '{Target}': up to date.", targetName);
                        return TargetStatus.UpToDate;
                    }
                }
                catch (Exception ex)
                {
                    RecordFailure(targetName, "incremental check", ex);
                    return TargetStatus.Failed;
                }
            }

            // The target's finally steps run only if one of its own steps started.
            var started = false;
            var ok = true;

            if (target.RunStepsConcurrently)
            {
                if (steps.Count > 0)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        ok = false;
                    }
                    else
                    {
                        started = true;
                        var results = await Task.WhenAll(steps.Select(step => Task.Run(() => RunStepAsync(targetName, step, teardown: false, parallel: steps.Count > 1)))).ConfigureAwait(false);
                        ok = results.All(result => result);
                    }
                }
            }
            else
            {
                foreach (var step in steps)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        ok = false;
                        break;
                    }

                    started = true;
                    if (!await RunStepAsync(targetName, step, teardown: false).ConfigureAwait(false))
                    {
                        ok = false;
                        break;
                    }
                }
            }

            if (started && target.FinallySteps.Count > 0)
            {
                ok = await RunTeardownAsync(targetName, target.FinallySteps).ConfigureAwait(false) && ok;
            }

            if (fingerprint is not null)
            {
                try
                {
                    if (!ok)
                    {
                        incremental.Value.Forget(targetName);
                    }
                    else if (!incremental.Value.Record(targetName, fingerprint, target.IncrementalSpec!, variables))
                    {
                        TargetLogger(targetName).LogWarning("Target '{Target}' succeeded, but its outputs match no files, so it will run again next time.", targetName);
                    }
                }
                catch (Exception ex)
                {
                    RecordFailure(targetName, "recording incremental state", ex);
                    ok = false;
                }
            }

            if (ok)
            {
                return TargetStatus.Succeeded;
            }

            lock (failuresLock)
            {
                return failedTargets.Contains(targetName) ? TargetStatus.Failed : TargetStatus.Cancelled;
            }
        }

        // Finally steps run in order, each even if one before it failed, and the run's
        // cancellation doesn't stop them (a step's own timeout still does).
        async Task<bool> RunTeardownAsync(string targetName, List<StepDefinition> steps)
        {
            if (targetName == FinallyLabel)
            {
                logger.LogInformation("Running the workflow's finally steps.");
            }
            else
            {
                TargetLogger(targetName).LogInformation("Running finally steps for target '{Target}'.", targetName);
            }

            var ok = true;
            foreach (var step in steps)
            {
                ok = await RunStepAsync(targetName, step, teardown: true).ConfigureAwait(false) && ok;
            }

            return ok;
        }

        async Task<bool> RunStepAsync(string targetName, StepDefinition step, bool teardown, bool parallel = false)
        {
            var runToken = teardown ? CancellationToken.None : cancellation.Token;

            string displayName;
            try
            {
                displayName = VariableExpander.Expand(step.DisplayName, variables);
            }
            catch (LoomException ex)
            {
                RecordFailure(targetName, step.DisplayName, ex);
                RecordStep(targetName, step.DisplayName, teardown, "failed", 0, TimeSpan.Zero, ex.Message);
                return false;
            }

            // Checked right before the step would start, so it sees what earlier steps set.
            if (step.Condition is not null)
            {
                bool run;
                try
                {
                    run = step.Condition(workflowContext);
                }
                catch (Exception ex)
                {
                    RecordFailure(targetName, displayName, ex);
                    RecordStep(targetName, displayName, teardown, "failed", 0, TimeSpan.Zero, ex.Message);
                    return false;
                }

                if (!run)
                {
                    TargetLogger(targetName).LogInformation("Skipping step '{DisplayName}': condition not met.", displayName);
                    RecordStep(targetName, displayName, teardown, "skipped-condition", 0, TimeSpan.Zero, null);
                    return true;
                }
            }

            IReadOnlyList<string>? hookFiles = null;
            if (affected?.HookFiles?.GetValueOrDefault(targetName, affected.Changes.Files) is { } filesOfTarget)
            {
                try
                {
                    hookFiles = HookFileList.For(step, filesOfTarget, workflowContext.WorkingDirectory, variables);
                }
                catch (LoomException ex)
                {
                    RecordFailure(targetName, displayName, ex);
                    RecordStep(targetName, displayName, teardown, "failed", 0, TimeSpan.Zero, ex.Message);
                    return false;
                }

                // Given no files, a formatter would do them all, or complain.
                if (hookFiles.Count == 0 && HookFileList.IsUsedBy(step))
                {
                    TargetLogger(targetName).LogInformation("Skipping step '{DisplayName}': none of the hook's files are for it.", displayName);
                    RecordStep(targetName, displayName, teardown, "skipped-condition", 0, TimeSpan.Zero, null);
                    return true;
                }
            }

            // With --max-parallel, wait for a free slot; the wait doesn't count as the step running.
            SlotRelease? slot = null;
            if (slots is not null)
            {
                try
                {
                    await slots.WaitAsync(runToken).ConfigureAwait(false);
                    slot = new SlotRelease(slots);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }

            using var slotRelease = slot;

            // Labelled when its lines could interleave with another step's; tasks log through stepWorkflow.
            var label = StepLabel(targetName, displayName, parallel);
            var targetLogger = TargetLogger(targetName);
            var stepLogger = label is null ? targetLogger : new LabelLogger(targetLogger, label);
            var stepWorkflow = label is null && held is null ? workflowContext : workflowContext.WithLogger(stepLogger);

            // Disposed on return, closing the step's CI log group. With --group-output the target's
            // whole block is one group instead, printed when it finishes.
            using var group = held is null ? stepGroups.Begin(redactor.Redact(displayName)) : null;

            var stopwatch = Stopwatch.StartNew();
            var attempts = Math.Max(1, step.Retries + 1);
            var tried = 0;

            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                if (Stopping())
                {
                    return Finish(false, "cancelled");
                }

                tried = attempt;
                stepLogger.LogInformation("==> {DisplayName}{AttemptSuffix}", displayName, attempts > 1 ? $" (attempt {attempt}/{attempts})" : "");

                using var timeoutCts = step.Timeout is not null
                    ? CancellationTokenSource.CreateLinkedTokenSource(runToken)
                    : null;
                if (timeoutCts is not null)
                {
                    timeoutCts.CancelAfter(step.Timeout!.Value);
                }

                var stepToken = timeoutCts?.Token ?? runToken;

                Exception? failure;
                try
                {
                    var stepContext = new StepContext
                    {
                        Workflow = stepWorkflow,
                        DisplayName = displayName,
                        Inputs = ExpandInputs(step, hookFiles),
                        RawInputs = step.Inputs,
                        ListInputs = VariableExpander.ExpandLists(step.ListInputs, variables, hookFiles),
                        HookFiles = hookFiles,
                    };

                    await step.Task.ExecuteAsync(stepContext, stepToken).ConfigureAwait(false);
                    return Finish(true, "succeeded");
                }
                catch (OperationCanceledException) when (Stopping())
                {
                    // The overall run is aborting (fail-fast, Ctrl+C) - not this step's own doing.
                    return Finish(false, "cancelled");
                }
                catch (OperationCanceledException) when (timeoutCts is not null && timeoutCts.IsCancellationRequested)
                {
                    failure = new LoomTaskException($"Step '{displayName}' timed out after {step.Timeout}.");
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                if (attempt < attempts && !Stopping())
                {
                    var delay = RetryBackoff.DelayAfter(step.RetryDelay, attempt);
                    stepLogger.LogWarning("Step '{DisplayName}' failed (attempt {Attempt}/{Attempts}): {Message} - {Retrying}.", displayName, attempt, attempts, failure.Message, RetryBackoff.Describe(delay));

                    try
                    {
                        await Task.Delay(delay, runToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return Finish(false, "cancelled");
                    }

                    continue;
                }

                if (step.ContinueOnError)
                {
                    stepLogger.LogWarning("Step '{DisplayName}' failed, but is allowed to: {Message}", displayName, failure.Message);
                    ci.Warning(redactor.Redact($"{displayName} failed, but is allowed to: {failure.Message}"));
                    return Finish(true, "failed-allowed", failure.Message);
                }

                RecordFailure(targetName, displayName, failure);
                return Finish(false, "failed", failure.Message);
            }

            return false;

            // Finally steps ignore the run's cancellation; other steps stop for it.
            bool Stopping() => !teardown && cancellation.IsCancellationRequested;

            bool Finish(bool result, string status, string? error = null)
            {
                RecordStep(targetName, displayName, teardown, status, tried, stopwatch.Elapsed, error);
                return result;
            }
        }

        // One using $(hook.files) stays as written: whether it may depends on whether the task takes a list.
        Dictionary<string, string> ExpandInputs(StepDefinition step, IReadOnlyList<string>? hookFiles) =>
            step.Inputs.ToDictionary(
                input => input.Key,
                input => hookFiles is not null && HookFileList.IsUsedIn(input.Value) ? input.Value : VariableExpander.Expand(input.Value, variables),
                StringComparer.OrdinalIgnoreCase);

        // Where a target's lines go: held until it finishes with --group-output, else straight out.
        // The workflow's own finally steps run after every target, so they're never held.
        ILogger TargetLogger(string targetName) =>
            held is null || targetName == FinallyLabel ? logger : held.For(targetName);

        // No label when nothing could run alongside: one target at a time, and steps in order.
        string? StepLabel(string targetName, string displayName, bool parallel) =>
            parallel ? (labelTargets ? $"{targetName}/{displayName}" : displayName)
            : labelTargets ? targetName : null;

        void RecordStep(string targetName, string stepName, bool isFinally, string status, int attempts, TimeSpan duration, string? error)
        {
            var started = runClock.Elapsed - duration;
            lock (failuresLock)
            {
                stepRecords.Add(new StepRecord(targetName, stepName, isFinally, status, attempts, started, duration, error));
            }
        }

        void RecordFailure(string targetName, string stepName, Exception error)
        {
            lock (failuresLock)
            {
                failures.Add(new StepFailure(targetName, stepName, error));
                failedTargets.Add(targetName);
            }

            // A LoomException's message is the whole story; anything else is a bug worth a stack trace.
            TargetLogger(targetName).LogError(error is LoomException ? null : error, "Step '{DisplayName}' failed: {Message}", stepName, error.Message);
            ci.Error(redactor.Redact($"{stepName}: {error.Message}"));

            if (!continueOnError)
            {
                cancellation.Cancel();
            }
        }
    }

    private static bool StepMatches(StepDefinition step, string filter) =>
        string.Equals(step.DisplayName, filter, StringComparison.OrdinalIgnoreCase)
        || string.Equals(step.Task.Name, filter, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gives each parameter not set with <c>--set</c> its value from its environment variable (an
    /// empty one counts as unset) or its default, and returns the ones that have neither.
    /// </summary>
    /// <param name="plan">The targets this run would run. A parameter some target <see cref="TargetBuilder.Requires"/> is only required when one of those targets is in it.</param>
    /// <param name="templated">Gets the name of each parameter that took its default, whose value may use <c>$(other)</c>.</param>
    private List<(WorkflowParameter Parameter, List<string> NeededBy)> ResolveParameters(RunArguments options, ConcurrentDictionary<string, string> variables, IReadOnlySet<string> plan, List<string> templated)
    {
        var missing = new List<(WorkflowParameter, List<string>)>();
        foreach (var parameter in _parameters)
        {
            if (options.VariableOverrides.ContainsKey(parameter.Name))
            {
                continue;
            }

            var fromEnvironment = parameter.FromEnvironment is null ? null : Environment.GetEnvironmentVariable(parameter.FromEnvironment);
            if (!string.IsNullOrEmpty(fromEnvironment))
            {
                variables[parameter.Name] = fromEnvironment;
            }
            else if (parameter.DefaultValue is not null)
            {
                variables[parameter.Name] = parameter.DefaultValue;
                templated.Add(parameter.Name);
            }
            else
            {
                var requiredBy = TargetsRequiring(parameter.Name);
                var neededBy = requiredBy.Where(plan.Contains).ToList();
                if (requiredBy.Count == 0 || neededBy.Count > 0)
                {
                    missing.Add((parameter, neededBy));
                }
            }
        }

        return missing;
    }

    private List<string> TargetsRequiring(string parameterName) => _targets.Values
        .Where(target => target.RequiredParameters.Contains(parameterName, StringComparer.OrdinalIgnoreCase))
        .Select(target => target.Name)
        .ToList();

    private void RejectUnknownRequiredParameters()
    {
        foreach (var target in _targets.Values)
        {
            foreach (var name in target.RequiredParameters)
            {
                if (!_parameters.Any(parameter => string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new LoomException($"Target '{target.Name}' requires '{name}', which isn't a parameter; declare it with WithParameter (\"parameters\" in JSON).");
                }
            }
        }
    }

    private static string DescribeMissing(WorkflowParameter parameter, List<string> neededBy)
    {
        var description = parameter.Description is null ? "" : $" - {parameter.Description}";
        var environment = parameter.FromEnvironment is null ? "" : $" (or set the environment variable {parameter.FromEnvironment})";
        var targets = neededBy.Count == 0 ? "" : $" [needed by {string.Join(", ", neededBy.Select(name => $"'{name}'"))}]";
        return description + environment + targets;
    }

    private static void LogSummary(ILogger logger, List<string> order, IReadOnlyDictionary<string, TargetOutcome> outcomes, TargetOutcome? finallyOutcome)
    {
        var rows = order
            .Select(name => (Name: name, Outcome: outcomes.TryGetValue(name, out var outcome) ? outcome : new TargetOutcome(TargetStatus.Cancelled, null)))
            .ToList();

        if (finallyOutcome is not null)
        {
            rows.Add((FinallyLabel, finallyOutcome));
        }

        if (rows.Count == 0)
        {
            return;
        }

        var width = rows.Max(row => row.Name.Length);
        logger.LogInformation("Summary:");
        foreach (var (name, outcome) in rows)
        {
            logger.LogInformation("  {Target}  {Status}", name.PadRight(width), DescribeOutcome(outcome));
        }
    }

    /// <summary>At most this many failed steps are listed in the CI summary; the heading still counts them all.</summary>
    internal const int MaxSummaryFailures = 20;

    /// <summary>
    /// Markdown for the CI run's summary page: a heading with the run's result and time, a table of
    /// its targets, and the steps that failed, and failed but were allowed to.
    /// </summary>
    private string RunSummaryMarkdown(
        IReadOnlyList<string> requested,
        List<string> plan,
        IReadOnlyDictionary<string, TargetOutcome> outcomes,
        TargetOutcome? finallyOutcome,
        List<StepFailure> failures,
        List<StepRecord> allowedFailures,
        int exitCode,
        TimeSpan elapsed)
    {
        var (icon, result) = exitCode switch
        {
            0 => ("✅", "succeeded in"),
            CancelledExitCode => ("⛔", "was cancelled after"),
            _ => ("❌", "failed after"),
        };

        var markdown = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"### {icon} {SummaryText(Name)}: {SummaryText(string.Join(", ", requested))} {result} {FormatDuration(elapsed)}\n\n")
            .Append("| Target | Result | Time |\n")
            .Append("| --- | --- | ---: |\n");

        var rows = plan.Select(name => (Name: name, Outcome: outcomes.TryGetValue(name, out var outcome) ? outcome : new TargetOutcome(TargetStatus.Cancelled, null))).ToList();
        if (finallyOutcome is not null)
        {
            rows.Add((FinallyLabel, finallyOutcome));
        }

        foreach (var (name, outcome) in rows)
        {
            var status = outcome.Status switch
            {
                TargetStatus.Succeeded => "✅ succeeded",
                TargetStatus.Failed => "❌ failed",
                TargetStatus.SkippedCondition => "⏭️ skipped: condition not met",
                TargetStatus.UpToDate => "✅ up to date",
                TargetStatus.NotAffected => "➖ not affected",
                TargetStatus.SkippedDependencyFailed => "⏭️ skipped: a dependency failed",
                _ => outcome.Duration is null ? "➖ not run" : "⛔ cancelled",
            };
            var time = outcome.Duration is { } duration && outcome.Status is not (TargetStatus.SkippedCondition or TargetStatus.SkippedDependencyFailed or TargetStatus.UpToDate)
                ? FormatDuration(duration)
                : "";
            markdown.Append(CultureInfo.InvariantCulture, $"| {SummaryText(name)} | {status} | {time} |\n");
        }

        AppendSteps(markdown, "Failed", failures.Select(failure => (failure.Target, failure.Step, failure.Error.Message)).ToList());
        AppendSteps(markdown, "Failed, but allowed to", allowedFailures.Select(record => (record.Target, record.Step, record.Error ?? "")).ToList());
        return markdown.ToString();

        static void AppendSteps(StringBuilder markdown, string heading, List<(string Target, string Step, string Message)> steps)
        {
            if (steps.Count == 0)
            {
                return;
            }

            markdown.Append(CultureInfo.InvariantCulture, $"\n{heading}:\n\n");
            foreach (var (target, step, message) in steps.Take(MaxSummaryFailures))
            {
                markdown.Append(CultureInfo.InvariantCulture, $"- **[{SummaryText(target)}] {SummaryText(step)}**: {SummaryText(Shorten(message))}\n");
            }

            if (steps.Count > MaxSummaryFailures)
            {
                markdown.Append(CultureInfo.InvariantCulture, $"- ...and {steps.Count - MaxSummaryFailures} more\n");
            }
        }

        static string Shorten(string message) => message.Length <= 300 ? message : message[..297] + "...";
    }

    /// <summary>Text on one line, with the characters that would break a markdown table or start markup escaped.</summary>
    private static string SummaryText(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text.ReplaceLineEndings(" "))
        {
            if (c is '|' or '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '#')
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }

    private static string DescribeOutcome(TargetOutcome outcome) => outcome.Status switch
    {
        TargetStatus.Succeeded => $"succeeded in {FormatDuration(outcome.Duration)}",
        TargetStatus.Failed => $"failed after {FormatDuration(outcome.Duration)}",
        TargetStatus.SkippedCondition => "skipped: condition not met",
        TargetStatus.UpToDate => "up to date",
        TargetStatus.NotAffected => "not affected",
        TargetStatus.SkippedDependencyFailed => "skipped: a dependency failed",
        _ => outcome.Duration is null ? "not run" : $"cancelled after {FormatDuration(outcome.Duration)}",
    };

    internal static string FormatDuration(TimeSpan? duration)
    {
        var value = duration ?? TimeSpan.Zero;
        return value.TotalMinutes < 1
            ? value.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s"
            : $"{(int)value.TotalMinutes}m {value.Seconds:00}s";
    }

    private void PrintHelp()
    {
        Console.WriteLine($"{Name} - a Loom workflow");
        Console.WriteLine();
        Console.WriteLine("Usage: dotnet run <workflow file> -- [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine(RunArguments.OptionsHelp);
        Console.WriteLine();
        PrintList();
    }

    /// <summary>Prints each target (with its description and dependencies, the default marked) and each parameter.</summary>
    private void PrintList(AffectedPlan? affected = null)
    {
        var listed = ListedTargets(affected);
        Console.WriteLine(affected is null ? "Targets:" : $"Targets that would run, for {affected.Changes.Files.Count} changed file(s) {affected.Changes.Source}:");
        if (listed.Count == 0)
        {
            Console.WriteLine("  (none)");
        }
        else
        {
            var defaultName = DefaultTargetForList();
            var rows = listed
                .Select(target => (Label: string.Equals(target.Name, defaultName, StringComparison.OrdinalIgnoreCase) ? $"{target.Name} (default)" : target.Name, Details: DescribeTarget(target)))
                .ToList();

            PrintRows(rows);
        }

        if (_parameters.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Parameters (set with --set <name>=<value>):");
            PrintRows(_parameters.Select(parameter => (parameter.Name, DescribeParameter(parameter, TargetsRequiring(parameter.Name)))).ToList());
        }

        static string DescribeTarget(TargetBuilder target)
        {
            var details = new List<string>();
            if (target.DescriptionText is not null)
            {
                details.Add(target.DescriptionText);
            }

            if (target.Dependencies.Count > 0)
            {
                details.Add($"[depends on: {string.Join(", ", target.Dependencies)}]");
            }

            if (target.ExclusiveResources.Count > 0)
            {
                details.Add($"[exclusive: {string.Join(", ", target.ExclusiveResources)}]");
            }

            if (target.ConfirmationMessage is not null)
            {
                details.Add("[asks first]");
            }

            return string.Join(" ", details);
        }

        static string DescribeParameter(WorkflowParameter parameter, List<string> requiredBy)
        {
            var required = requiredBy.Count == 0 ? "required" : $"required by {string.Join(", ", requiredBy)}";
            var notes = new List<string>
            {
                parameter.DefaultValue switch
                {
                    null => required,
                    "" => "optional",
                    _ when parameter.Secret => "has a default",
                    var value => $"default: {value}",
                },
            };
            if (parameter.Secret)
            {
                notes.Add("secret");
            }

            if (parameter.FromEnvironment is not null)
            {
                notes.Add($"or environment variable {parameter.FromEnvironment}");
            }

            var notesText = $"({string.Join(", ", notes)})";
            return parameter.Description is null ? notesText : $"{parameter.Description} {notesText}";
        }

        static void PrintRows(List<(string Label, string Details)> rows)
        {
            var width = rows.Max(row => row.Label.Length);
            foreach (var (label, details) in rows)
            {
                Console.WriteLine(details.Length == 0 ? $"  {label}" : $"  {label.PadRight(width)}  {details}");
            }
        }
    }

    /// <summary>
    /// Asks about each target in <paramref name="targets"/> in turn; null when every one was
    /// confirmed, else the exit code to stop with: 1 when nobody can answer here (CI, or input
    /// redirected), <see cref="CancelledExitCode"/> when an answer wasn't yes.
    /// </summary>
    private int? Confirm(List<string> targets, IReadOnlyDictionary<string, string> variables, SecretRedactor redactor)
    {
        if (targets.Count == 0)
        {
            return null;
        }

        var names = string.Join(", ", targets.Select(name => $"'{_targets[name].Name}'"));
        var ci = CiEnvironment.Detect();
        if (ci != CiSystem.None || !ConfirmationPrompt.CanAsk)
        {
            var where = ci != CiSystem.None ? "this is a CI run" : "input isn't a console";
            Console.Error.WriteLine(
                $"loom: {names} need{(targets.Count == 1 ? "s" : "")} confirmation, and nobody can answer here ({where}). " +
                $"Pass --yes to run {(targets.Count == 1 ? "it" : "them")}.");
            return 1;
        }

        foreach (var name in targets)
        {
            var target = _targets[name];
            var message = target.ConfirmationMessage is { Length: > 0 } text
                ? redactor.Redact(VariableExpander.ExpandOrDefault(text, variables)) + " "
                : "";
            var answer = ConfirmationPrompt.Ask($"{message}Run '{target.Name}'? [y/N] ")?.Trim();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) && !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"loom: '{target.Name}' wasn't confirmed, so nothing ran.");
                return CancelledExitCode;
            }
        }

        return null;
    }

    /// <summary>Prints the plan, then what it found wrong with it; false when it found a problem a real run would fail on.</summary>
    private bool PrintDryRun(RunArguments options, List<List<string>> waves, ConcurrentDictionary<string, string> variables, SecretRedactor redactor, string? environmentFile, List<string> plan, AffectedPlan? affected)
    {
        var planned = new List<PlannedStep>();
        var requested = RequestedTargets(options);
        Console.WriteLine($"Dry run for target{(requested.Count > 1 ? "s" : "")} {string.Join(", ", requested.Select(name => $"'{name}'"))} - nothing will be executed:");
        if (options.Skip.Count > 0)
        {
            Console.WriteLine($"Skipped with --skip: {string.Join(", ", options.Skip)}");
        }

        if (environmentFile is not null)
        {
            Console.WriteLine($"Variables for the '{(variables.TryGetValue("environment", out var environment) ? environment : "")}' environment from {environmentFile}");
        }

        var asking = waves.SelectMany(wave => wave).Where(name => _targets[name].ConfirmationMessage is not null).Select(name => $"'{_targets[name].Name}'").ToList();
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

        var evaluationContext = new WorkflowContext
        {
            WorkingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory(),
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            VariableOverrides = options.VariableOverrides,
            Variables = variables,
            Redactor = redactor,
            Processes = _processes,
        };

        for (var waveIndex = 0; waveIndex < waves.Count; waveIndex++)
        {
            var wave = waves[waveIndex];
            var concurrencyNote = wave.Count > 1 ? " (these targets run concurrently)" : "";
            Console.WriteLine($"Wave {waveIndex + 1}{concurrencyNote}:");

            // Targets in one wave that share a resource take turns, in whatever order they get to it.
            foreach (var (resource, sharing) in wave
                .SelectMany(name => _targets[name].ExclusiveResources.Select(resource => (Resource: resource, Target: name)))
                .GroupBy(pair => pair.Resource, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => (group.Key, group.Select(pair => pair.Target).ToList())))
            {
                Console.WriteLine($"  {string.Join(", ", sharing)} take turns: each needs '{resource}' to itself");
            }


            foreach (var targetName in wave)
            {
                var target = _targets[targetName];

                try
                {
                    if (target.Condition is not null && !target.Condition(evaluationContext))
                    {
                        Console.WriteLine($"  [{targetName}] (skipped: condition not met)");
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    // May depend on a variable only set at runtime, so report it but keep planning.
                    Console.WriteLine($"  [{targetName}] (condition could not be evaluated: {redactor.Redact(ex.Message)})");
                }

                if (IsUpToDateForDryRun(target))
                {
                    Console.WriteLine($"  [{targetName}] (up to date: skipped)");
                    continue;
                }

                var steps = target.Steps.Where(step => options.OnlyStep is null || StepMatches(step, options.OnlyStep)).ToList();
                var parallelNote = target.RunStepsConcurrently ? " (steps run in parallel)" : "";

                if (steps.Count == 0)
                {
                    Console.WriteLine($"  [{targetName}]{parallelNote} (no steps)");
                    continue;
                }

                foreach (var step in steps)
                {
                    Console.WriteLine($"  [{targetName}]{parallelNote} {DescribeStep(step)}");
                    PrintVariablesSet(step);
                    planned.Add(new($"[{targetName}]", step, targetName, target.RunStepsConcurrently));
                }

                foreach (var step in target.FinallySteps)
                {
                    Console.WriteLine($"  [{targetName}] (finally) {DescribeStep(step)}");
                    PrintVariablesSet(step);
                    planned.Add(new($"[{targetName}] (finally)", step, targetName));
                }
            }

            Console.WriteLine();
        }

        if (_finallySteps.Count > 0)
        {
            Console.WriteLine("Finally (always runs):");
            foreach (var step in _finallySteps)
            {
                Console.WriteLine($"  {DescribeStep(step)}");
                PrintVariablesSet(step);
                planned.Add(new("(finally)", step, Target: null));
            }

            Console.WriteLine();
        }

        var findings = PlanCheck.Check(planned.Select(item => (item.Location, item.Step)), variables, inHook: affected?.HookFiles is not null);
        var problems = findings.Where(finding => finding.IsError).ToList();
        var unknowns = findings.Where(finding => !finding.IsError).ToList();
        if (problems.Count > 0)
        {
            Console.WriteLine("Problems (a real run would fail):");
            PrintFindings(problems);
        }

        if (unknowns.Count > 0)
        {
            Console.WriteLine("Unknown until run:");
            PrintFindings(unknowns);
        }

        PrintCollisions();
        PrintProgramsNotFound();
        Console.WriteLine(problems.Count switch
        {
            0 => "No problems found.",
            1 => "Found 1 problem.",
            _ => $"Found {problems.Count} problems.",
        });
        return problems.Count == 0;

        // Not problems either: the run works, but perhaps not with the value that was meant.
        void PrintCollisions()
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
            var (warnings, setInOrder) = VariableCollisions.Find(planned, dependencies, variables, options.VariableOverrides, declared);
            PrintSection("Variable name collisions:", warnings);
            PrintSection("Set more than once, in this order (the last value is kept):", setInOrder);
        }

        void PrintSection(string heading, IReadOnlyList<string> lines)
        {
            if (lines.Count == 0)
            {
                return;
            }

            Console.WriteLine(heading);
            foreach (var line in lines)
            {
                Console.WriteLine($"  {redactor.Redact(line)}");
            }

            Console.WriteLine();
        }

        // Not a problem with the plan, which may be for another machine: a build agent, say.
        void PrintProgramsNotFound()
        {
            if (_processes is not SystemProcessRunner)
            {
                return;
            }

            var (programs, _) = Programs.Find(planned.Select(item => (item.Location, item.Step, false)), variables);
            var notFound = programs.Where(program => program.Path is null && !program.IsPath).ToList();
            if (notFound.Count == 0)
            {
                return;
            }

            Console.WriteLine("Not on this machine:");
            foreach (var program in notFound)
            {
                Console.WriteLine($"  {redactor.Redact(program.Name)}, which {string.Join(", ", program.NeededBy)} would run. {Programs.Fix(program.Name)}");
            }

            Console.WriteLine();
        }

        void PrintFindings(List<PlanFinding> list)
        {
            foreach (var finding in list)
            {
                Console.WriteLine($"  {redactor.Redact(finding.Location)}: {redactor.Redact(finding.Message)}");
            }

            Console.WriteLine();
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

        void PrintVariablesSet(StepDefinition step)
        {
            var names = PlanCheck.VariablesSet(step, variables);
            if (names.Count > 0)
            {
                Console.WriteLine($"      sets {redactor.Redact(string.Join(", ", names))}");
            }
        }

        string DescribeStep(StepDefinition step)
        {
            var displayName = redactor.Redact(VariableExpander.ExpandOrDefault(step.DisplayName, variables));
            var retrySuffix = RetryBackoff.DescribePlan(step.Retries, step.RetryDelay);
            var timeoutSuffix = step.Timeout is { } timeout ? $" (timeout {timeout})" : "";

            // A step's condition may use a value an earlier step sets, so it isn't evaluated here.
            var conditionSuffix = step.Condition is not null ? " (if its condition holds)" : "";
            var allowedSuffix = step.ContinueOnError ? " (allowed to fail)" : "";
            return $"{displayName}{retrySuffix}{timeoutSuffix}{conditionSuffix}{allowedSuffix}";
        }
    }

    private void RejectParameterName(string name)
    {
        if (_parameters.Any(parameter => string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new LoomException($"'{name}' is already a parameter.");
        }
    }

    private TargetBuilder GetOrAddDefaultTarget()
    {
        if (!_targets.TryGetValue(DefaultTargetName, out var builder))
        {
            builder = new TargetBuilder(DefaultTargetName);
            _targets[DefaultTargetName] = builder;
        }

        return builder;
    }

    /// <summary>
    /// Resolves which target to run, then groups it and its dependencies into "waves": each
    /// wave's targets have no dependency relationship between them (every dependency is in an
    /// earlier wave). Waves give a valid start order and a readable dry-run plan; a real run
    /// doesn't wait for a whole wave, only for each target's own dependencies.
    /// </summary>
    private IReadOnlyList<string> RequestedTargets(RunArguments options) =>
        options.Targets.Count > 0 ? options.Targets : [_defaultTargetName ?? SoleTargetOrThrow()];

    /// <summary>
    /// The requested targets and what they depend on, in waves: each target is in a later wave than
    /// everything it depends on. <c>--no-deps</c> keeps only the requested targets; <c>--skip</c> leaves
    /// targets out. A target still waits for a dependency that is in the plan.
    /// </summary>
    /// <param name="only">When given, leave out every other target too.</param>
    private List<List<string>> ResolveWaves(RunArguments options, IReadOnlySet<string>? only = null)
    {
        var requested = RequestedTargets(options);

        var order = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var targetName in requested)
        {
            Visit(targetName, requiredBy: null);
        }

        foreach (var name in options.Skip)
        {
            if (!_targets.ContainsKey(name))
            {
                throw new LoomException($"Unknown target '{name}' given to --skip. Available targets: {string.Join(", ", _targets.Keys.Order())}");
            }
        }

        var plan = new HashSet<string>(options.NoDependencies ? requested : order, StringComparer.OrdinalIgnoreCase);
        plan.ExceptWith(options.Skip);
        if (only is not null)
        {
            plan.IntersectWith(only);
        }

        order = order.Where(plan.Contains).ToList();

        var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var current in order)
        {
            var dependencies = _targets[current].Dependencies.Where(plan.Contains).ToList();
            levels[current] = dependencies.Count == 0 ? 0 : dependencies.Max(d => levels[d]) + 1;
        }

        var waveCount = levels.Count == 0 ? 0 : levels.Values.Max() + 1;
        var waves = new List<List<string>>(waveCount);
        for (var level = 0; level < waveCount; level++)
        {
            waves.Add(order.Where(t => levels[t] == level).ToList());
        }

        return waves;

        void Visit(string current, string? requiredBy)
        {
            if (visited.Contains(current))
            {
                return;
            }

            if (!_targets.TryGetValue(current, out var target))
            {
                var suffix = requiredBy is null ? "" : $" (required by target '{requiredBy}')";
                throw new LoomException(
                    $"Unknown target '{current}'{suffix}. Available targets: {string.Join(", ", _targets.Keys.Order())}");
            }

            if (!visiting.Add(current))
            {
                throw new LoomException($"Target dependency cycle detected: '{current}' depends on itself, directly or indirectly.");
            }

            foreach (var dependency in target.Dependencies)
            {
                Visit(dependency, current);
            }

            visiting.Remove(current);
            visited.Add(current);
            order.Add(current);
        }
    }

    private string SoleTargetOrThrow() => _targets.Count switch
    {
        0 => throw new LoomException("This workflow defines no steps or targets."),
        1 => _targets.Keys.Single(),
        _ => throw new LoomException(
            $"Specify --target <name>, or call .DefaultTarget(...) in the workflow. Available targets: {string.Join(", ", _targets.Keys.Order())}"),
    };

    private static ConcurrentDictionary<string, string> MergeVariables(
        IReadOnlyDictionary<string, string> defaults,
        IReadOnlyDictionary<string, string> overrides)
    {
        var merged = new ConcurrentDictionary<string, string>(defaults, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in overrides)
        {
            merged[key] = value;
        }

        return merged;
    }

    private sealed record StepFailure(string Target, string Step, Exception Error);

    private sealed record WorkflowParameter(string Name, string? Description, string? FromEnvironment, bool Secret, string? DefaultValue);

    private enum TargetStatus
    {
        Succeeded,
        Failed,
        SkippedCondition,
        SkippedDependencyFailed,
        Cancelled,
        UpToDate,
        NotAffected,
    }

    private sealed record TargetOutcome(TargetStatus Status, TimeSpan? Duration);

    private sealed record StepRecord(string Target, string Step, bool Finally, string Status, int Attempts, TimeSpan Started, TimeSpan Duration, string? Error);

    private sealed class SlotRelease(SemaphoreSlim slots) : IDisposable
    {
        public void Dispose() => slots.Release();
    }
}
