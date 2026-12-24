using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Git;

/// <summary>
/// Sets variables describing the repository's current commit, for versioning, image tags and
/// labels: <c>git_commit</c>, <c>git_short_commit</c>, <c>git_branch</c>, <c>git_tag</c>,
/// <c>git_version</c> and <c>git_dirty</c> (with the default prefix).
/// </summary>
/// <remarks>
/// <para>CI systems usually check out a commit rather than a branch. Then the branch, and a tag
/// git can't see in a shallow clone, come from the CI system's own variables: <c>GITHUB_HEAD_REF</c>
/// and <c>GITHUB_REF</c> in GitHub Actions, <c>BUILD_SOURCEBRANCH</c> in Azure Pipelines.</para>
/// <para>A variable given with <c>--set</c> isn't overwritten, so <c>--set git_version=1.2.3-dev</c> still wins.</para>
/// </remarks>
[TaskDescription("Sets variables describing the current commit, for versions, image tags and labels: git_commit, git_short_commit, git_branch, git_tag, git_version and git_dirty.")]
public sealed class GitInfoTask : ITask, IRunsPrograms, ISetsVariables
{
    private static readonly string[] VariableNames = ["commit", "short_commit", "branch", "tag", "version", "dirty"];

    public string Name => "git-info";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["git"];

    /// <summary>The repository, relative to the workflow's working directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The repository, relative to the working directory. Defaults to the working directory.")]
    public InputString Directory { get; init; }

    /// <summary>Starts every variable's name. Defaults to <c>git_</c>.</summary>
    [TaskInput(Description = "What every variable's name starts with. Defaults to git_.")]
    public InputString VariablePrefix { get; init; }

    /// <summary>
    /// What a release tag starts with; a digit must follow it, so <c>vscode-v1.0.0</c> isn't a <c>v</c>
    /// release tag. <c>git_version</c> is the tag without it (<c>v1.2.3</c> gives <c>1.2.3</c>), and
    /// empty when the commit has no such tag. Defaults to <c>v</c>; an empty prefix makes any tag a version.
    /// </summary>
    [TaskInput(Description = "What a release tag starts with, followed by a digit; git_version is the tag without it, so v1.2.3 gives 1.2.3. Defaults to v.")]
    public InputString TagPrefix { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "directory", "variablePrefix", "tagPrefix");
        var repository = Path.Combine(context.Workflow.WorkingDirectory, options.Get("directory", Directory, "."));
        var prefix = options.Get("variablePrefix", VariablePrefix, "git_");

        // An empty tag prefix is allowed (any tag is a version), so it's read without the "unset means default" rule.
        var tagPrefix = TagPrefix.IsSet || context.Inputs.ContainsKey("tagPrefix") ? options.GetOptional("tagPrefix", TagPrefix) ?? "" : "v";

        var commit = await GitAsync(context, repository, cancellationToken, "rev-parse", "HEAD").ConfigureAwait(false);
        var shortCommit = await GitAsync(context, repository, cancellationToken, "rev-parse", "--short", "HEAD").ConfigureAwait(false);
        var branch = await GitAsync(context, repository, cancellationToken, "rev-parse", "--abbrev-ref", "HEAD").ConfigureAwait(false);
        if (branch == "HEAD")
        {
            branch = BranchFromCi() ?? "";
        }

        var tags = (await GitAsync(context, repository, cancellationToken, "tag", "--points-at", "HEAD", "--sort=-v:refname").ConfigureAwait(false))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var tag = tags.FirstOrDefault(IsReleaseTag)
            ?? tags.FirstOrDefault()
            ?? TagFromCi(commit)
            ?? "";
        var version = IsReleaseTag(tag) ? tag[tagPrefix.Length..] : "";

        var status = await GitAsync(context, repository, cancellationToken, "status", "--porcelain").ConfigureAwait(false);
        var dirty = status.Length > 0 ? "true" : "false";

        Set(context, prefix + "commit", commit);
        Set(context, prefix + "short_commit", shortCommit);
        Set(context, prefix + "branch", branch);
        Set(context, prefix + "tag", tag);
        Set(context, prefix + "version", version);
        Set(context, prefix + "dirty", dirty);

        // With a prefix, a digit must follow it: "v1.2.3" is a release, "vscode-v1.0.0" isn't.
        bool IsReleaseTag(string candidate) =>
            candidate.Length > tagPrefix.Length
            && candidate.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase)
            && (tagPrefix.Length == 0 || char.IsAsciiDigit(candidate[tagPrefix.Length]));

        context.Workflow.Logger.LogInformation(
            "Commit {Commit}{Branch}{Tag}{Dirty}",
            shortCommit,
            branch.Length > 0 ? $" on {branch}" : " (detached)",
            tag.Length > 0 ? $", tag {tag}" + (version.Length > 0 ? $" (version {version})" : "") : ", no tag",
            dirty == "true" ? ", with uncommitted changes" : "");
    }

    /// <summary>The six variables, each starting with <c>variablePrefix</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        var prefix = VariablePrefix.IsSet ? VariablePrefix.Template! : inputs.GetValueOrDefault("variablePrefix") is { } input && !string.IsNullOrWhiteSpace(input) ? input : "git_";
        return VariableNames.Select(name => prefix + name);
    }

    private static void Set(StepContext context, string name, string value)
    {
        if (!context.Workflow.VariableOverrides.ContainsKey(name))
        {
            context.Workflow.Variables[name] = value;
        }
    }

    private static async Task<string> GitAsync(StepContext context, string repository, CancellationToken cancellationToken, params string[] arguments)
    {
        var output = new StringBuilder();
        await ProcessRunner.RunCheckedAsync(
            context,
            $"git {string.Join(' ', arguments)}",
            "git",
            arguments,
            new ProcessRunOptions { CapturedOutput = output, LogStandardOutput = false },
            cancellationToken,
            repository).ConfigureAwait(false);

        return output.ToString().Trim();
    }

    private static string? BranchFromCi() =>
        NonEmpty(Environment.GetEnvironmentVariable("GITHUB_HEAD_REF"))       // a pull request's source branch
        ?? After(Environment.GetEnvironmentVariable("GITHUB_REF"), "refs/heads/")
        ?? After(Environment.GetEnvironmentVariable("BUILD_SOURCEBRANCH"), "refs/heads/");

    // Only when the CI run is for this very commit; a later commit in the same run isn't tagged.
    private static string? TagFromCi(string commit)
    {
        var githubSha = Environment.GetEnvironmentVariable("GITHUB_SHA");
        if (string.Equals(githubSha, commit, StringComparison.OrdinalIgnoreCase) && After(Environment.GetEnvironmentVariable("GITHUB_REF"), "refs/tags/") is { } githubTag)
        {
            return githubTag;
        }

        var azureSha = Environment.GetEnvironmentVariable("BUILD_SOURCEVERSION");
        return string.Equals(azureSha, commit, StringComparison.OrdinalIgnoreCase)
            ? After(Environment.GetEnvironmentVariable("BUILD_SOURCEBRANCH"), "refs/tags/")
            : null;
    }

    private static string? After(string? value, string prefix) =>
        value is not null && value.StartsWith(prefix, StringComparison.Ordinal) && value.Length > prefix.Length ? value[prefix.Length..] : null;

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
