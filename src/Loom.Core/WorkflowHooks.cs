namespace Loom.Core;

public sealed partial class Workflow
{
    private readonly Dictionary<string, IReadOnlyList<string>> _hooks = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs these targets as a git hook, once <c>loom hooks install</c> has set it up. Only the targets
    /// the hook's files affect run, as with <c>--affected-files</c> (see <see cref="TargetBuilder.Paths"/>): the
    /// staged files for <c>pre-commit</c> and <c>commit-msg</c>, those in the commits being pushed for
    /// <c>pre-push</c>, and those the merge changed for <c>post-merge</c>. Any other hook runs all its targets.
    /// For example: <c>.Hook("pre-commit", "format", "lint")</c>.
    /// </summary>
    /// <param name="name">A hook git runs on a developer's machine, e.g. <c>pre-commit</c>.</param>
    /// <param name="targets">The targets to run.</param>
    public Workflow Hook(string name, params string[] targets)
    {
        if (!GitHooks.Names.Contains(name, StringComparer.Ordinal))
        {
            throw new LoomException($"'{name}' isn't a git hook Loom can run. It can run: {string.Join(", ", GitHooks.Names)}.");
        }

        if (targets.Length == 0 || targets.Any(string.IsNullOrWhiteSpace))
        {
            throw new LoomException($"The {name} hook needs the names of the targets to run.");
        }

        if (!_hooks.TryAdd(name, targets))
        {
            throw new LoomException($"The {name} hook is already defined; give it all its targets at once.");
        }

        return this;
    }

    /// <summary>The options to run a hook's targets with; null when there's nothing to run.</summary>
    private async Task<RunArguments?> ResolveHookAsync(RunArguments options, CancellationToken cancellationToken)
    {
        var name = options.Hook!;
        if (GitHooks.TurnedOff)
        {
            return null;
        }

        if (!_hooks.TryGetValue(name, out var targets))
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
        return nothingToDo
            ? null
            : options with { Targets = targets, HookFiles = files, GroupOutput = options.GroupOutput ?? true };
    }
}
