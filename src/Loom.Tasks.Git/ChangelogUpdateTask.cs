using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Git;

/// <summary>
/// Adds the conventional commits since the last release to a changelog's <c>## Unreleased</c>
/// section: <c>feat</c> under Added, <c>fix</c> under Fixed, <c>perf</c> under Changed, and breaking
/// changes under a heading of their own. What's there already stays as it is. Sets
/// <c>changelog_added</c> to the number of entries added.
/// </summary>
/// <remarks>
/// A comment above the section, which Markdown doesn't show, says which commit it was last updated
/// at, so an entry that has since been reworded or deleted isn't added again. A commit that
/// changes the changelog itself is left out, since whoever made it has written its entry.
/// </remarks>
[TaskDescription("Adds the conventional commits since the last release to the Unreleased section of CHANGELOG.md, grouped by type, leaving what's there as it is. Sets changelog_added to the number of entries added.")]
public sealed class ChangelogUpdateTask : ITask, IRunsPrograms, ISetsVariables
{
    private const string AddedVariable = "changelog_added";
    private const string Breaking = "Breaking changes";
    private static readonly string[] DefaultSections = ["feat=Added", "fix=Fixed", "perf=Changed"];

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private static readonly Regex Reverts = new(@"^This reverts commit (?<commit>[0-9a-f]{7,64})", RegexOptions.CultureInvariant | RegexOptions.Multiline, Timeout);
    private static readonly Regex Tag = new(@"(`[^`]*`)|<(?=[A-Za-z/!])", RegexOptions.CultureInvariant, Timeout);

    public string Name => "changelog-update";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["git"];

    /// <summary>The changelog, relative to the working directory. Made if it isn't there. Defaults to <c>CHANGELOG.md</c>.</summary>
    [TaskInput(Description = "The changelog, relative to the working directory. Made if it isn't there. Defaults to CHANGELOG.md.")]
    public InputString File { get; init; }

    /// <summary>The repository, relative to the working directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The repository, relative to the working directory. Defaults to the working directory.")]
    public InputString Directory { get; init; }

    /// <summary>What a release tag starts with; a digit must follow it. Defaults to <c>v</c>.</summary>
    [TaskInput(Description = "What a release tag starts with, followed by a version such as 1.2.0. Defaults to v. Commits before the nearest one are left out.")]
    public InputString TagPrefix { get; init; }

    /// <summary>Only the commits that change files matching these patterns, e.g. <c>src/Api/**</c>. With <see cref="Projects"/> as well, either counts.</summary>
    [TaskInput(Description = "Only the commits that change files matching these patterns, relative to the workflow's working directory, e.g. src/Api/**. One starting with ! excludes. With project as well, either counts.")]
    public IReadOnlyList<InputString>? Paths { get; init; }

    /// <summary>Only the commits that change files in these .NET projects' folders, or in those of the projects they reference.</summary>
    [TaskInput(Name = "project", Description = "Only the commits that change files in these .NET projects' folders, or in those of the projects they reference, e.g. src/Api/Api.csproj. Relative to the workflow's working directory.")]
    public IReadOnlyList<InputString>? Projects { get; init; }

    /// <summary>
    /// The commit types to include and the heading each goes under, as <c>type=Heading</c>, in the order
    /// of the headings. Defaults to <c>feat=Added</c>, <c>fix=Fixed</c> and <c>perf=Changed</c>. A breaking change is always included.
    /// </summary>
    [TaskInput(Description = "The commit types to include and the heading each goes under, as type=Heading, in the order of the headings. Defaults to feat=Added, fix=Fixed and perf=Changed. Breaking changes of any type are always included, under Breaking changes.")]
    public IReadOnlyList<InputString>? Sections { get; init; }

    /// <summary>Work in a shallow clone, where tags and commits may be missing. Defaults to false.</summary>
    [TaskInput(Description = "Work in a shallow clone anyway, where tags and commits may be missing. Defaults to false: a shallow clone is an error.")]
    public bool? AllowShallow { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "file", "directory", "tagPrefix", "paths", "project", "sections", "allowShallow");
        var logger = context.Workflow.Logger;
        var file = options.Get("file", File, "CHANGELOG.md");
        var path = Path.GetFullPath(Path.Combine(context.Workflow.WorkingDirectory, file));
        var repository = Path.Combine(context.Workflow.WorkingDirectory, options.Get("directory", Directory, "."));
        var sections = ParseSections(context, options.GetList("sections", Sections));

        if (!options.GetBool("allowShallow", AllowShallow))
        {
            await ReleaseHistory.RequireFullAsync(context, repository, "the tags and commits the entries come from", cancellationToken).ConfigureAwait(false);
        }

        var scope = await CommitScope.CreateAsync(context, repository, options.GetList("paths", Paths), options.GetList("project", Projects), cancellationToken).ConfigureAwait(false);
        var (tag, _, _) = await ReleaseHistory.NearestTagAsync(context, repository, ReleaseHistory.TagPrefix(context, options, TagPrefix), cancellationToken).ConfigureAwait(false);

        var bytes = System.IO.File.Exists(path) ? await System.IO.File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : [];
        var hasMark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var text = Encoding.UTF8.GetString(hasMark ? bytes.AsSpan(3) : bytes);

        List<string> revisions = ["HEAD"];
        if (tag.Length > 0)
        {
            revisions.Add("^refs/tags/" + tag);
        }

        if (Changelog.UpdatedAt(text) is { } updatedAt)
        {
            if (await IsInHistoryAsync(context, repository, updatedAt, cancellationToken).ConfigureAwait(false))
            {
                revisions.Add("^" + updatedAt);
            }
            else
            {
                logger.LogWarning(
                    "'{File}' was last updated at {Commit}, which isn't in this branch's history, perhaps because it was squashed. Going back to {Start}: check for entries that were reworded.",
                    file, updatedAt[..7], tag.Length > 0 ? tag : "the first commit");
            }
        }

        var commits = await CommitLog.ReadAsync(context, repository, revisions, withFiles: true, withMerges: false, cancellationToken).ConfigureAwait(false);
        var candidates = WithoutReverted(context, commits)
            .Where(scope.Includes)
            .Where(commit => !scope.FilesOf(commit).Contains(path, StringComparer.OrdinalIgnoreCase))
            .Reverse()
            .ToList();
        var entries = candidates.SelectMany(commit => Entry(commit, sections)).ToList();

        var added = 0;
        if (entries.Count > 0)
        {
            var head = await ReleaseHistory.GitAsync(context, repository, cancellationToken, "rev-parse", "HEAD").ConfigureAwait(false);
            (text, added) = Changelog.Add(text, head, [Breaking, .. sections.Select(section => section.Heading).Distinct(StringComparer.OrdinalIgnoreCase)], entries);
        }

        // Only then, so that running it again with nothing to add changes nothing.
        if (added > 0)
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await System.IO.File.WriteAllTextAsync(path, text, new UTF8Encoding(hasMark), cancellationToken).ConfigureAwait(false);
        }

        if (!context.Workflow.VariableOverrides.ContainsKey(AddedVariable))
        {
            context.Workflow.Variables[AddedVariable] = added.ToString(CultureInfo.InvariantCulture);
        }

        logger.LogInformation(
            "New entries in '{File}': {Added}, from {Count} commit(s), of which {Others} left out for their type",
            file, added, candidates.Count, candidates.Count - entries.Count);
    }

    /// <summary><c>changelog_added</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs) => [AddedVariable];

    private static List<(string Type, string Heading)> ParseSections(StepContext context, IReadOnlyList<string> given) =>
        (given.Count > 0 ? given : DefaultSections)
            .Select(item => item.Split('=', 2, StringSplitOptions.TrimEntries) is [{ Length: > 0 } type, { Length: > 0 } heading]
                ? (type, heading)
                : throw ReleaseHistory.Fail(context, $"'sections' expects type=Heading items, such as feat=Added, got '{item}'."))
            .ToList();

    /// <summary>Leaves out each commit that a later one reverts, and the one that reverts it.</summary>
    private static List<LoggedCommit> WithoutReverted(StepContext context, IReadOnlyList<LoggedCommit> newestFirst)
    {
        var reverted = new HashSet<LoggedCommit>(ReferenceEqualityComparer.Instance);
        var kept = new List<LoggedCommit>();
        foreach (var commit in newestFirst.Where(commit => !reverted.Contains(commit)))
        {
            if (Reverts.Match(commit.Message) is not { Success: true } match)
            {
                kept.Add(commit);
            }
            else if (newestFirst.FirstOrDefault(other => match.Groups["commit"].Value.StartsWith(other.Hash, StringComparison.Ordinal)) is { } target)
            {
                reverted.Add(target);
            }
            else
            {
                kept.Add(commit);
                context.Workflow.Logger.LogWarning(
                    "{Commit} reverts {Target}, from before the last update or release. Change its entry by hand if it has one.", commit.Hash, match.Groups["commit"].Value[..7]);
            }
        }

        return kept.Where(commit => !reverted.Contains(commit)).ToList();
    }

    private static IEnumerable<(string Heading, string Entry)> Entry(LoggedCommit commit, IReadOnlyList<(string Type, string Heading)> sections)
    {
        if (ConventionalCommit.Parse(commit.Message) is not { } conventional)
        {
            return [];
        }

        var heading = conventional.IsBreaking
            ? Breaking
            : sections.FirstOrDefault(section => section.Type.Equals(conventional.Type, StringComparison.OrdinalIgnoreCase)).Heading;
        if (heading is null)
        {
            return [];
        }

        var entry = $"- {(conventional.Scope is { } scope ? $"**{Escape(scope)}:** " : "")}{Escape(conventional.Subject)}";
        return [(heading, conventional.BreakingNote is { } note ? $"{entry}\n  {Escape(note)}" : entry)];
    }

    // Outside `code`, List<T> would lose its <T> as an HTML tag.
    private static string Escape(string text) => Tag.Replace(text, match => match.Groups[1].Success ? match.Value : "\\<");

    private static async Task<bool> IsInHistoryAsync(StepContext context, string repository, string commit, CancellationToken cancellationToken) =>
        await ProcessRunner.RunAsync(
            context,
            "git",
            ["merge-base", "--is-ancestor", commit, "HEAD"],
            new ProcessRunOptions { LogStandardOutput = false, LogStandardError = false },
            cancellationToken,
            repository).ConfigureAwait(false) == 0;
}
