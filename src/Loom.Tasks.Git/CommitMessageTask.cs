using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Git;

/// <summary>
/// Checks that commit messages are conventional commits: <c>type(scope): subject</c>, with a
/// <c>!</c> before the colon for a breaking change. In a <c>commit-msg</c> hook it checks the
/// message being committed. Anywhere else, such as in CI, it checks the commits since
/// <see cref="Since"/>, so one target does both.
/// </summary>
/// <remarks>Merges, reverts, and <c>fixup!</c> and <c>squash!</c> commits always pass, since git writes their messages.</remarks>
[TaskDescription("Checks that commit messages are conventional commits, such as feat(api): add paging. In a commit-msg hook it checks the message being committed; elsewhere, such as in CI, the commits since a branch or tag.")]
public sealed class CommitMessageTask : ITask
{
    private const string MessageFileVariable = "hook.message_file";

    // Ends each commit in git log's output; not something a message has in it.
    private const char RecordSeparator = '\u001e';

    private static readonly string[] DefaultTypes =
        ["build", "chore", "ci", "docs", "feat", "fix", "perf", "refactor", "revert", "style", "test"];

    public string Name => "commit-message";

    /// <summary>The repository, relative to the working directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The repository, relative to the working directory. Defaults to the working directory.")]
    public InputString Directory { get; init; }

    /// <summary>The types a commit can have. Defaults to build, chore, ci, docs, feat, fix, perf, refactor, revert, style and test.</summary>
    [TaskInput(Description = "The types a commit can have. Defaults to build, chore, ci, docs, feat, fix, perf, refactor, revert, style and test.")]
    public IReadOnlyList<InputString>? Types { get; init; }

    /// <summary>The scopes a commit can have, e.g. the names of a repository's projects. Defaults to any.</summary>
    [TaskInput(Description = "The scopes a commit can have, e.g. the names of the repository's projects. Defaults to any.")]
    public IReadOnlyList<InputString>? Scopes { get; init; }

    /// <summary>Every commit must have a scope. Defaults to false.</summary>
    [TaskInput(Description = "Every commit must have a scope. Defaults to false.")]
    public bool? RequireScope { get; init; }

    /// <summary>The most characters the first line can have. Defaults to 100.</summary>
    [TaskInput(Description = "The most characters the message's first line can have. Defaults to 100.")]
    public int? MaxLength { get; init; }

    /// <summary>
    /// Outside a hook, checks the commits that aren't in this branch, tag or commit, e.g.
    /// <c>origin/main</c>. Not used in a hook, which has a message to check.
    /// </summary>
    [TaskInput(Description = "Outside a hook, check the commits that aren't in this branch, tag or commit, e.g. origin/main. A hook checks the message being committed instead.")]
    public InputString Since { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "directory", "types", "scopes", "requireScope", "maxLength", "since");
        var repository = Path.Combine(context.Workflow.WorkingDirectory, options.Get("directory", Directory, "."));
        var types = options.GetList("types", Types, SplitAtCommas);
        var rules = new Rules(
            types.Count > 0 ? types : DefaultTypes,
            options.GetList("scopes", Scopes, SplitAtCommas),
            options.GetBool("requireScope", RequireScope),
            options.GetInt("maxLength", MaxLength) ?? 100);
        if (rules.MaxLength < 1)
        {
            throw Fail(context, $"'maxLength' must be 1 or more, got {rules.MaxLength}.");
        }

        if (context.Workflow.Variables.TryGetValue(MessageFileVariable, out var file) && !string.IsNullOrWhiteSpace(file))
        {
            var text = await File.ReadAllTextAsync(Path.Combine(context.Workflow.WorkingDirectory, file), cancellationToken).ConfigureAwait(false);
            var message = WithoutComments(text, await CommentPrefixAsync(context, repository, cancellationToken).ConfigureAwait(false));
            if (rules.Problem(message) is { } problem)
            {
                throw Fail(context, problem);
            }

            context.Workflow.Logger.LogInformation("Commit message is fine: {Message}", ConventionalCommit.FirstLine(message));
            return;
        }

        var since = options.GetOptional("since", Since)
            ?? throw Fail(context, "there's no commit message to check. Run it from a commit-msg hook, or set 'since', e.g. to origin/main, to check the commits since then.");
        await CheckCommitsAsync(context, repository, since, rules, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CheckCommitsAsync(StepContext context, string repository, string since, Rules rules, CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        await ProcessRunner.RunCheckedAsync(
            context,
            $"git log {since}..HEAD",
            "git",
            ["log", "--no-merges", "--reverse", "--format=%h %B%x1e", "--end-of-options", $"{since}..HEAD"],
            new ProcessRunOptions { CapturedOutput = output, LogStandardOutput = false, OutputEncoding = Encoding.UTF8 },
            cancellationToken,
            repository).ConfigureAwait(false);

        var commits = output.ToString().Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var failed = 0;
        foreach (var commit in commits)
        {
            var parts = commit.Split(' ', 2);
            if (rules.Problem(parts.Length > 1 ? parts[1] : "") is { } problem)
            {
                failed++;
                context.Workflow.Logger.LogError("{Commit}: {Problem}", parts[0], problem);
            }
        }

        if (failed > 0)
        {
            throw Fail(context, $"{failed} of the {commits.Length} commit(s) since {since} need a different message. git rebase -i {since} can reword them.");
        }

        context.Workflow.Logger.LogInformation("Checked the messages of {Count} commit(s) since {Since}.", commits.Length, since);
    }

    /// <summary>What git leaves out of the message: comment lines, and everything after the line <c>git commit --verbose</c> puts above the diff.</summary>
    internal static string WithoutComments(string text, string commentPrefix)
    {
        var scissors = commentPrefix + " ------------------------ >8 ------------------------";
        return string.Join('\n', text.ReplaceLineEndings("\n").Split('\n')
            .TakeWhile(line => line != scissors)
            .Where(line => !line.StartsWith(commentPrefix, StringComparison.Ordinal))).Trim();
    }

    private static async Task<string> CommentPrefixAsync(StepContext context, string repository, CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        await ProcessRunner.RunAsync(
            context,
            "git",
            ["config", "--get", "core.commentChar"],
            new ProcessRunOptions { CapturedOutput = output, LogStandardOutput = false, LogStandardError = false },
            cancellationToken,
            repository).ConfigureAwait(false);

        // With auto, git picks a character the message doesn't use, which is # unless a line starts with it.
        return output.ToString().Trim() is { Length: > 0 } prefix && !prefix.Equals("auto", StringComparison.OrdinalIgnoreCase) ? prefix : "#";
    }

    private static string[] SplitAtCommas(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static LoomTaskException Fail(StepContext context, string message) => new($"Step '{context.DisplayName}': {message}");

    internal sealed record Rules(IReadOnlyList<string> Types, IReadOnlyList<string> Scopes, bool RequireScope, int MaxLength)
    {
        /// <summary>What's wrong with a message, or null.</summary>
        public string? Problem(string message)
        {
            var line = ConventionalCommit.FirstLine(message);
            if (line.Length == 0)
            {
                return "the commit message is empty.";
            }

            if (ConventionalCommit.IsGenerated(message))
            {
                return null;
            }

            if (ConventionalCommit.Parse(message) is not { } commit)
            {
                var example = (Types.Contains("feat") ? "feat" : Types[0]) + (Scopes.Count > 0 ? $"({Scopes[0]})" : "");
                return $"\"{line}\" should start with a type and a colon, such as \"{example}: {line}\". The types are {string.Join(", ", Types)}.";
            }

            var problems = new List<string>();
            if (!Types.Contains(commit.Type, StringComparer.OrdinalIgnoreCase))
            {
                problems.Add($"'{commit.Type}' isn't one of the types: {string.Join(", ", Types)}.");
            }

            if (commit.Scope is null)
            {
                if (RequireScope)
                {
                    problems.Add($"it needs a scope, such as \"{commit.Type}({(Scopes.Count > 0 ? Scopes[0] : "scope")}): {commit.Subject}\"." + ScopeList());
                }
            }
            else if (Scopes.Count > 0)
            {
                // A commit about several projects: feat(api,web): ...
                problems.AddRange(SplitAtCommas(commit.Scope)
                    .Where(scope => !Scopes.Contains(scope, StringComparer.OrdinalIgnoreCase))
                    .Select(scope => $"'{scope}' isn't one of the scopes." + ScopeList()));
            }

            var length = line.EnumerateRunes().Count();
            if (length > MaxLength)
            {
                problems.Add($"the first line has {length} characters, and can have {MaxLength}. Put the details after a blank line.");
            }

            return problems.Count == 0 ? null : $"\"{line}\": {string.Join(" ", problems)}";
        }

        private string ScopeList() => Scopes.Count > 0 ? $" The scopes are {string.Join(", ", Scopes)}." : "";
    }
}
