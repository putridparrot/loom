namespace Loom.Core;

public sealed partial class Workflow
{
    private sealed record HookDefinition(IReadOnlyList<string> Targets, bool Restage);

    private readonly Dictionary<string, HookDefinition> _hooks = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs these targets as a git hook, once <c>loom hooks install</c> has set it up. Only the targets
    /// the hook's files affect run, as with <c>--affected-files</c> (see <see cref="TargetBuilder.Paths"/>): the
    /// staged files for <c>pre-commit</c> and <c>commit-msg</c>, those in the commits being pushed for
    /// <c>pre-push</c>, and those the merge changed for <c>post-merge</c>. Any other hook runs all its targets.
    /// For example: <c>.Hook("pre-commit", "format", "lint")</c>.
    /// </summary>
    /// <param name="name">A hook git runs on a developer's machine, e.g. <c>pre-commit</c>.</param>
    /// <param name="targets">The targets to run.</param>
    public Workflow Hook(string name, params string[] targets) => Hook(name, targets, restage: false);

    /// <summary>
    /// The same, for a <c>pre-commit</c> hook whose targets change files, such as a formatter's:
    /// <c>.Hook("pre-commit", ["format", "lint"], restage: true)</c>.
    /// </summary>
    /// <param name="name">The hook.</param>
    /// <param name="targets">The targets to run.</param>
    /// <param name="restage">
    /// Add what the targets change in the staged files to the commit. If they change a file that also
    /// has changes you haven't staged, the hook fails instead, since those would be committed too.
    /// </param>
    public Workflow Hook(string name, IReadOnlyList<string> targets, bool restage)
    {
        if (!GitHooks.Names.Contains(name, StringComparer.Ordinal))
        {
            throw new LoomException($"'{name}' isn't a git hook Loom can run. It can run: {string.Join(", ", GitHooks.Names)}.");
        }

        if (targets.Count == 0 || targets.Any(string.IsNullOrWhiteSpace))
        {
            throw new LoomException($"The {name} hook needs the names of the targets to run.");
        }

        if (restage && name != "pre-commit")
        {
            throw new LoomException($"Only the pre-commit hook can restage files, not {name}.");
        }

        if (!_hooks.TryAdd(name, new HookDefinition(targets, restage)))
        {
            throw new LoomException($"The {name} hook is already defined; give it all its targets at once.");
        }

        return this;
    }

    /// <summary>Says so when a run's workflow has git hooks that this clone doesn't, as a fresh one doesn't.</summary>
    private async Task WarnOfHooksNotInstalledAsync(RunArguments options, Microsoft.Extensions.Logging.ILogger logger, CancellationToken cancellationToken)
    {
        // A test's fake process runner shouldn't see a git command that isn't the workflow's.
        if (_hooks.Count == 0 || options.InHook || GitHooks.TurnedOff || _processes is not SystemProcessRunner || _workflowFiles is not [var workflow, ..])
        {
            return;
        }

        try
        {
            var missing = await GitHooks.NotInstalledAsync(_hooks.Keys.Order(StringComparer.Ordinal), Path.GetFullPath(workflow), _processes, cancellationToken).ConfigureAwait(false);
            if (missing.Count > 0)
            {
                var file = ChangedFiles.RelativePath(Directory.GetCurrentDirectory(), workflow);
                Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(
                    logger,
                    "This workflow's git hooks aren't installed in this clone: {Hooks}. To install them, run: loom hooks install {File}",
                    string.Join(", ", missing),
                    file.Contains(' ') ? $"\"{file}\"" : file);
            }
        }
        catch (Exception ex) when (ex is LoomException or IOException or UnauthorizedAccessException)
        {
            // Without git, say. Not worth failing a run for.
        }
    }

    private async Task<int> RunHookAsync(RunArguments options, Microsoft.Extensions.Logging.ILogger? logger, CancellationToken cancellationToken)
    {
        try
        {
            if (await ResolveHookAsync(options, cancellationToken).ConfigureAwait(false) is not { } run)
            {
                return 0;
            }

            if (options.DryRun || run.HookFiles is null || !_hooks[options.Hook!].Restage)
            {
                return await RunAsync(run, logger, cancellationToken).ConfigureAwait(false);
            }

            var workingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory();
            var restaging = await Restaging.StartAsync(
                GitHooks.Git(options.Hook!, workingDirectory, _processes, cancellationToken), workingDirectory, run.HookFiles.Files).ConfigureAwait(false);
            var exitCode = await RunAsync(run, logger, cancellationToken).ConfigureAwait(false);
            if (exitCode == 0 && await restaging.FinishAsync(cancellationToken, _processes).ConfigureAwait(false) is { Count: > 0 } added)
            {
                Console.Error.WriteLine($"loom: added what the targets changed to the commit: {string.Join(", ", added)}");
            }

            return exitCode;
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
    }

    /// <summary>The options to run a hook's targets with; null when there's nothing to run.</summary>
    private async Task<RunArguments?> ResolveHookAsync(RunArguments options, CancellationToken cancellationToken)
    {
        var name = options.Hook!;
        if (GitHooks.TurnedOff)
        {
            return null;
        }

        if (!_hooks.TryGetValue(name, out var hook))
        {
            // The installed script can outlive the hook, on an older branch for example.
            Console.Error.WriteLine($"loom: this workflow has no {name} hook, so nothing ran.");
            return null;
        }

        var input = options.HookInput;
        if (input is null && name == "pre-push" && Console.IsInputRedirected)
        {
            input = await Console.In.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        var (files, nothingToDo) = await GitHooks.FilesAsync(
            name, options.HookArguments, input, options.WorkingDirectory ?? Directory.GetCurrentDirectory(), _processes, cancellationToken).ConfigureAwait(false);
        if (nothingToDo)
        {
            return null;
        }

        var overrides = options.VariableOverrides;
        if (GitHooks.WithMessageFile.Contains(name) && options.HookArguments.Count > 0)
        {
            overrides = new Dictionary<string, string>(overrides, StringComparer.OrdinalIgnoreCase) { [HookFileList.MessageFile] = options.HookArguments[0] };
        }

        return options with
        {
            Hook = null,
            InHook = true,
            Targets = hook.Targets,
            HookFiles = files,
            VariableOverrides = overrides,
            Brief = !options.Verbose && options.GroupOutput != false,
            GroupOutput = options.GroupOutput ?? true,
        };
    }
}
