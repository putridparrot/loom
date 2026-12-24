using System.Globalization;
using System.Text.RegularExpressions;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Git;

/// <summary>
/// Works out a SemVer version for any commit from the nearest release tag, so builds between
/// releases get versions too: a tagged commit gets the tag's version (<c>v1.2.0</c> gives
/// <c>1.2.0</c>); three commits later gives <c>1.2.1-alpha.3</c>; after a pre-release tag such
/// as <c>v2.0.0-rc.1</c>, two commits give <c>2.0.0-rc.1.2</c>; with no tag at all,
/// <c>0.0.1-alpha.N</c> for N commits. With <see cref="Paths"/> or <see cref="Projects"/>, only the commits
/// that change those files count, so each project in a repository has its own version. Sets <c>build_version</c>, <c>build_version_core</c>,
/// <c>build_prerelease</c>, <c>build_height</c> and <c>build_tag</c> (with the default prefix).
/// </summary>
/// <remarks>
/// The commit count needs the history, so a shallow clone is an error unless
/// <see cref="AllowShallow"/>; in GitHub Actions, check out with <c>fetch-depth: 0</c>.
/// A variable given with <c>--set</c> isn't overwritten.
/// </remarks>
[TaskDescription("Works out a SemVer version for any commit from the nearest release tag: v1.2.0 gives 1.2.0, and three commits later 1.2.1-alpha.3. Can bump by the commit messages, and count only one project's commits. Sets build_version, build_version_core, build_prerelease, build_height and build_tag.")]
public sealed class GitVersionTask : ITask, IRunsPrograms, ISetsVariables
{
    private static readonly string[] VariableNames = ["version", "version_core", "prerelease", "height", "tag"];
    private static readonly Regex Identifiers = new(@"^[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public string Name => "git-version";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["git"];

    /// <summary>The repository, relative to the working directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The repository, relative to the working directory. Defaults to the working directory.")]
    public InputString Directory { get; init; }

    /// <summary>What a release tag starts with; a digit must follow it. Defaults to <c>v</c>.</summary>
    [TaskInput(Description = "What a release tag starts with, followed by a version such as 1.2.0. Defaults to v. Other tags are ignored.")]
    public InputString TagPrefix { get; init; }

    /// <summary>
    /// What a commit after a release tag bumps: <c>patch</c> (default), <c>minor</c> or <c>major</c>; or
    /// <c>conventional</c>, which goes by the messages of the commits since the tag: a breaking change bumps
    /// major (minor before 1.0.0), <c>feat</c> minor, and anything else patch.
    /// </summary>
    [TaskInput(Description = "What a commit after a release tag bumps: patch (the default), minor or major. 1.2.0 then gives 1.2.1, 1.3.0 or 2.0.0 as the core. Or conventional, to go by the messages of the commits since the tag: a breaking change bumps major (minor before 1.0.0), feat minor, anything else patch.")]
    public InputString Increment { get; init; }

    /// <summary>
    /// Counts only the commits that change files matching these patterns, relative to the workflow's working
    /// directory, e.g. <c>src/Api/**</c>. With <see cref="Projects"/> as well, either counts.
    /// </summary>
    [TaskInput(Description = "Count only the commits that change files matching these patterns, relative to the workflow's working directory, e.g. src/Api/**. One starting with ! excludes. With project as well, either counts. When no commit since the tag does, the version is the tag's.")]
    public IReadOnlyList<InputString>? Paths { get; init; }

    /// <summary>Counts only the commits that change files in these .NET projects' folders, or in those of the projects they reference.</summary>
    [TaskInput(Name = "project", Description = "Count only the commits that change files in these .NET projects' folders, or in those of the projects they reference, e.g. src/Api/Api.csproj. Relative to the workflow's working directory.")]
    public IReadOnlyList<InputString>? Projects { get; init; }

    /// <summary>The pre-release label for a commit after a release tag. Defaults to <c>alpha</c>.</summary>
    [TaskInput(Description = "The pre-release label for a commit after a release tag, before the commit count: alpha (the default) gives 1.2.1-alpha.3.")]
    public InputString PrereleaseLabel { get; init; }

    /// <summary>SemVer build metadata to add after a <c>+</c>, e.g. <c>$(git_short_commit)</c>.</summary>
    [TaskInput(Description = "Build metadata added to build_version after a +, e.g. $(git_short_commit) or a CI build number. Dot-separated letters, digits and hyphens.")]
    public InputString BuildMetadata { get; init; }

    /// <summary>Starts every variable's name. Defaults to <c>build_</c>.</summary>
    [TaskInput(Description = "What every variable's name starts with. Defaults to build_.")]
    public InputString VariablePrefix { get; init; }

    /// <summary>Work in a shallow clone, where the commit count may be wrong. Defaults to false.</summary>
    [TaskInput(Description = "Work in a shallow clone anyway, where tags and the commit count may be missing. Defaults to false: a shallow clone is an error.")]
    public bool? AllowShallow { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "directory", "tagPrefix", "increment", "paths", "project", "prereleaseLabel", "buildMetadata", "variablePrefix", "allowShallow");
        var repository = Path.Combine(context.Workflow.WorkingDirectory, options.Get("directory", Directory, "."));
        var prefix = options.Get("variablePrefix", VariablePrefix, "build_");
        var label = options.Get("prereleaseLabel", PrereleaseLabel, "alpha").Trim();
        var increment = options.Get("increment", Increment, "patch").Trim().ToLowerInvariant();
        var metadata = options.GetOptional("buildMetadata", BuildMetadata)?.Trim();
        var allowShallow = options.GetBool("allowShallow", AllowShallow);
        var tagPrefix = ReleaseHistory.TagPrefix(context, options, TagPrefix);

        if (!Identifiers.IsMatch(label))
        {
            throw Fail(context, $"'prereleaseLabel' must be dot-separated letters, digits and hyphens, got '{label}'.");
        }

        if (metadata is not null && !Identifiers.IsMatch(metadata))
        {
            throw Fail(context, $"'buildMetadata' must be dot-separated letters, digits and hyphens, got '{metadata}'.");
        }

        if (increment is not ("patch" or "minor" or "major" or "conventional"))
        {
            throw Fail(context, $"'increment' must be patch, minor, major or conventional, got '{increment}'.");
        }

        var scope = await CommitScope.CreateAsync(context, repository, options.GetList("paths", Paths), options.GetList("project", Projects), cancellationToken).ConfigureAwait(false);

        if (!allowShallow)
        {
            await ReleaseHistory.RequireFullAsync(context, repository, "the tags and commit count the version comes from", cancellationToken).ConfigureAwait(false);
        }

        var (tag, baseVersion, height) = await ReleaseHistory.NearestTagAsync(context, repository, tagPrefix, cancellationToken).ConfigureAwait(false);

        if ((height > 0 || tag.Length == 0) && (scope.IsLimited || increment == "conventional"))
        {
            var commits = await CommitLog.ReadAsync(
                context, repository, tag.Length > 0 ? ["HEAD", $"^refs/tags/{tag}"] : ["HEAD"], withFiles: scope.IsLimited, withMerges: true, cancellationToken).ConfigureAwait(false);
            if (scope.IsLimited)
            {
                commits = commits.Where(scope.Includes).ToList();
                height = commits.Count;
            }

            if (increment == "conventional")
            {
                increment = ConventionalIncrement(context, commits, baseVersion);
            }
        }

        SemVersion version;
        if (height == 0 && tag.Length > 0)
        {
            version = baseVersion with { Metadata = null };
        }
        else if (baseVersion.Prerelease is { } existing)
        {
            version = baseVersion with { Prerelease = $"{existing}.{height}", Metadata = null };
        }
        else
        {
            var core = increment switch
            {
                "major" => new SemVersion(baseVersion.Major + 1, 0, 0),
                "minor" => new SemVersion(baseVersion.Major, baseVersion.Minor + 1, 0),
                _ => new SemVersion(baseVersion.Major, baseVersion.Minor, baseVersion.Patch + 1),
            };
            version = core with { Prerelease = $"{label}.{height}" };
        }

        version = version with { Metadata = metadata };

        Set(context, prefix + "version", version.ToString());
        Set(context, prefix + "version_core", version.Core);
        Set(context, prefix + "prerelease", version.Prerelease ?? "");
        Set(context, prefix + "height", height.ToString(CultureInfo.InvariantCulture));
        Set(context, prefix + "tag", tag);

        context.Workflow.Logger.LogInformation(
            "Version {Version} ({Where})",
            version,
            tag.Length == 0 ? $"no {tagPrefix}x.y.z tag; {height} commit(s)"
                : height == 0 ? !scope.IsLimited ? $"tagged {tag}" : $"nothing it's about has changed since {tag}"
                : $"{height} commit(s) after {tag}");
    }

    private static string ConventionalIncrement(StepContext context, IReadOnlyList<LoggedCommit> commits, SemVersion from)
    {
        // Before 1.0.0 anything may change, and going to 1.0.0 is for a person to decide.
        var breaking = from.Major == 0 ? "minor" : "major";
        var parsed = commits.Select(commit => (Commit: commit, Conventional: ConventionalCommit.Parse(commit.Message))).ToList();
        var (deciding, increment) =
            parsed.FirstOrDefault(item => item.Conventional is { IsBreaking: true }).Commit is { } breaks ? (breaks, breaking)
            : parsed.FirstOrDefault(item => "feat".Equals(item.Conventional?.Type, StringComparison.OrdinalIgnoreCase)).Commit is { } adds ? (adds, "minor")
            : (null, "patch");
        if (deciding is not null && from.Prerelease is null)
        {
            context.Workflow.Logger.LogInformation(
                "Bumping the {Increment} version for {Commit} {Message}", increment, deciding.Hash, ConventionalCommit.FirstLine(deciding.Message));
        }

        return increment;
    }

    /// <summary>The five variables, each starting with <c>variablePrefix</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        var prefix = VariablePrefix.IsSet ? VariablePrefix.Template! : inputs.GetValueOrDefault("variablePrefix") is { } input && !string.IsNullOrWhiteSpace(input) ? input : "build_";
        return VariableNames.Select(name => prefix + name);
    }

    private static void Set(StepContext context, string name, string value)
    {
        if (!context.Workflow.VariableOverrides.ContainsKey(name))
        {
            context.Workflow.Variables[name] = value;
        }
    }

    private static LoomTaskException Fail(StepContext context, string message) => ReleaseHistory.Fail(context, message);
}

/// <summary>A SemVer 2.0 version, ordered by SemVer precedence (build metadata doesn't count).</summary>
internal sealed record SemVersion(int Major, int Minor, int Patch, string? Prerelease = null, string? Metadata = null) : IComparable<SemVersion>
{
    private static readonly Regex Pattern = new(
        @"^(?<major>\d+)\.(?<minor>\d+)(?:\.(?<patch>\d+))?(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+(?<meta>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    public string Core => $"{Major}.{Minor}.{Patch}";

    /// <summary><c>1.2.3</c>, <c>1.2.3-rc.1</c> or <c>1.2</c> (patch 0), with optional build metadata; null for anything else.</summary>
    public static SemVersion? Parse(string text)
    {
        var match = Pattern.Match(text);
        if (!match.Success
            || !int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return null;
        }

        var patch = 0;
        if (match.Groups["patch"].Success && !int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out patch))
        {
            return null;
        }

        return new SemVersion(
            major,
            minor,
            patch,
            match.Groups["pre"].Success ? match.Groups["pre"].Value : null,
            match.Groups["meta"].Success ? match.Groups["meta"].Value : null);
    }

    public int CompareTo(SemVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var core = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (core != 0)
        {
            return core;
        }

        // A release ranks above its pre-releases.
        if (Prerelease is null || other.Prerelease is null)
        {
            return (Prerelease is null).CompareTo(other.Prerelease is null);
        }

        var mine = Prerelease.Split('.');
        var theirs = other.Prerelease.Split('.');
        for (var i = 0; i < Math.Min(mine.Length, theirs.Length); i++)
        {
            var myNumber = int.TryParse(mine[i], NumberStyles.None, CultureInfo.InvariantCulture, out var a);
            var theirNumber = int.TryParse(theirs[i], NumberStyles.None, CultureInfo.InvariantCulture, out var b);
            var result = (myNumber, theirNumber) switch
            {
                (true, true) => a.CompareTo(b),
                (true, false) => -1,     // numeric identifiers rank below alphanumeric ones
                (false, true) => 1,
                _ => string.CompareOrdinal(mine[i], theirs[i]),
            };
            if (result != 0)
            {
                return result;
            }
        }

        return mine.Length.CompareTo(theirs.Length);
    }

    public override string ToString() =>
        Core + (Prerelease is null ? "" : "-" + Prerelease) + (Metadata is null ? "" : "+" + Metadata);
}
