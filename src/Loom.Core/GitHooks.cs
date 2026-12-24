namespace Loom.Core;

/// <summary>Git's client-side hooks, and which files each is about.</summary>
internal static class GitHooks
{
    /// <summary>Set by <c>loom hooks run</c> to the index the commit uses, which for <c>git commit -a</c> isn't the repository's own.</summary>
    internal const string IndexVariable = "LOOM_HOOK_INDEX";

    /// <summary>The hooks git runs on a developer's machine. A name that isn't here would be a hook that never runs.</summary>
    public static readonly IReadOnlyList<string> Names =
    [
        "pre-commit", "prepare-commit-msg", "commit-msg", "post-commit", "pre-merge-commit", "post-merge", "pre-push",
        "pre-rebase", "post-rewrite", "post-checkout", "applypatch-msg", "pre-applypatch", "post-applypatch", "pre-auto-gc",
    ];

    /// <summary>The hooks git gives the file holding the commit message, as the first argument.</summary>
    public static readonly IReadOnlyList<string> WithMessageFile = ["commit-msg", "prepare-commit-msg", "applypatch-msg"];

    /// <summary>True when hooks are turned off with <c>LOOM_HOOKS=0</c>, or this is a CI run, where they'd repeat the pipeline.</summary>
    public static bool TurnedOff => Environment.GetEnvironmentVariable("LOOM_HOOKS") == "0" || CiEnvironment.Detect() != CiSystem.None;

    /// <summary>The files a hook is about.</summary>
    /// <param name="name">The hook.</param>
    /// <param name="arguments">What git gave it: for pre-push, the remote's name first.</param>
    /// <param name="input">What git wrote to its standard input, for pre-push; null when there's none to read.</param>
    /// <returns>
    /// Null files when the hook isn't about any, so all its targets run; <c>NothingToDo</c> when there's
    /// nothing to check at all, such as a push that only deletes a branch.
    /// </returns>
    public static async Task<(ChangedFiles? Files, bool NothingToDo)> FilesAsync(
        string name, IReadOnlyList<string> arguments, string? input, string workingDirectory, IProcessRunner processes, CancellationToken cancellationToken)
    {
        var git = Git(name, workingDirectory, processes, cancellationToken);
        switch (name)
        {
            case "pre-commit" or "prepare-commit-msg" or "commit-msg" or "pre-merge-commit":
                return (ChangedFiles.Of(await git.DiffAsync("--cached").ConfigureAwait(false), "staged"), false);

            case "post-merge" when await git.HasCommitAsync("ORIG_HEAD").ConfigureAwait(false):
                return (ChangedFiles.Of(await git.DiffAsync("ORIG_HEAD", "HEAD").ConfigureAwait(false), "in the merge"), false);

            case "pre-push" when input is not null:
                return await PushedAsync(git, arguments.FirstOrDefault(), input).ConfigureAwait(false);

            default:
                return (null, false);
        }
    }

    /// <summary>Git, reading the index of the commit being made.</summary>
    public static GitQuery Git(string hook, string workingDirectory, IProcessRunner processes, CancellationToken cancellationToken) =>
        new($"The {hook} hook", workingDirectory, processes, cancellationToken, Environment.GetEnvironmentVariable(IndexVariable) is { Length: > 0 } index ? index : null);

    // Git writes "<local ref> <local commit> <remote ref> <remote commit>" for each ref it pushes.
    private static async Task<(ChangedFiles? Files, bool NothingToDo)> PushedAsync(GitQuery git, string? remote, string input)
    {
        var pushes = input.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' '))
            .Where(fields => fields.Length == 4 && !IsZero(fields[1]))
            .Select(fields => (Local: fields[1], Remote: fields[3]))
            .ToList();
        if (pushes.Count == 0)
        {
            return (null, true);
        }

        var files = new List<string>();
        foreach (var (local, there) in pushes)
        {
            var from = !IsZero(there) && await git.HasCommitAsync(there).ConfigureAwait(false)
                ? there
                : await SplitFromDefaultBranchAsync(git, remote, local).ConfigureAwait(false);

            // With nothing to compare with, such as the first push to an empty repository, it's every file.
            files.AddRange(await (from is null
                ? git.ListAsync("ls-tree", "-r", "--name-only", "--full-tree", local)
                : git.DiffAsync(from, local)).ConfigureAwait(false));
        }

        return (ChangedFiles.Of(files, "in the commits being pushed"), false);
    }

    private static async Task<string?> SplitFromDefaultBranchAsync(GitQuery git, string? remote, string commit)
    {
        // A remote given as a URL has no branches here.
        foreach (var branch in (string[])["HEAD", "main", "master"])
        {
            var (code, split, _) = await git.RunAsync("merge-base", $"refs/remotes/{remote}/{branch}", commit).ConfigureAwait(false);
            if (code == 0 && split.Length > 0)
            {
                return split;
            }
        }

        return null;
    }

    // A ref that isn't there; as long as a commit's hash, whichever kind the repository uses.
    private static bool IsZero(string commit) => commit.All(c => c == '0');
}
