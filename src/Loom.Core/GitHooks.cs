namespace Loom.Core;

/// <summary>Git's client-side hooks, and which files each is about.</summary>
internal static class GitHooks
{
    /// <summary>Set by <c>loom hooks run</c> to the index the commit uses, which for <c>git commit -a</c> isn't the repository's own.</summary>
    internal const string IndexVariable = "LOOM_HOOK_INDEX";

    /// <summary>Where <c>loom hooks install</c> writes its scripts, from the repository's root, and what it sets <c>core.hooksPath</c> to.</summary>
    internal const string InstalledPath = ".loom/hooks";

    /// <summary>A workflow's path as an installed script has it.</summary>
    public static string Quote(string workflow) => "'" + workflow.Replace("'", "'\\''") + "'";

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

    /// <summary>How a workflow's hooks are set up in a clone.</summary>
    /// <param name="NotInstalled">Those that git won't run.</param>
    /// <param name="OtherPath">Where git takes its hooks from, if another tool has them: it may run Loom itself.</param>
    /// <param name="InRepository">False where there's no repository, or git couldn't say.</param>
    public sealed record State(IReadOnlyList<string> NotInstalled, string? OtherPath = null, bool InRepository = true);

    /// <summary>
    /// Those of <paramref name="hooks"/> that git won't run for this workflow. None where another tool
    /// has git's hooks, since it may run Loom itself, or where there's no repository.
    /// </summary>
    public static async Task<IReadOnlyList<string>> NotInstalledAsync(
        IEnumerable<string> hooks, string workflow, IProcessRunner processes, CancellationToken cancellationToken) =>
        (await StateAsync(hooks, workflow, processes, cancellationToken).ConfigureAwait(false)).NotInstalled;

    /// <summary>Whether <paramref name="hooks"/> are installed in the clone a workflow is in.</summary>
    public static async Task<State> StateAsync(
        IEnumerable<string> hooks, string workflow, IProcessRunner processes, CancellationToken cancellationToken)
    {
        // A linked worktree has a .git file rather than a folder.
        var folder = Path.GetDirectoryName(workflow)!;
        var root = folder;
        while (root is not null && !Path.Exists(Path.Combine(root, ".git")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root is null)
        {
            return new State([], InRepository: false);
        }

        var git = new GitQuery("Checking the git hooks", folder, processes, cancellationToken);
        var (exitCode, hooksPath, _) = await git.RunAsync("config", "--get", "core.hooksPath").ConfigureAwait(false);

        // 1 is "not set"; anything else means git couldn't say.
        if (exitCode > 1)
        {
            return new State([], InRepository: false);
        }

        if (exitCode == 0 && hooksPath != InstalledPath)
        {
            return new State([], hooksPath);
        }

        var name = Quote(ChangedFiles.RelativePath(root, workflow));
        return new State(hooks.Where(hook => exitCode == 1 || !IsInstalled(Path.Combine(root, InstalledPath, hook), name)).ToList());
    }

    /// <summary>Whether an installed script runs a workflow, given <see cref="Quote">as the script has it</see>.</summary>
    public static bool IsInstalled(string script, string quotedWorkflow) =>
        File.Exists(script) && File.ReadAllText(script).Contains($" {quotedWorkflow} ", FileGlob.PathComparison);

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
