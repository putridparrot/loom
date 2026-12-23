using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Git;

/// <summary>
/// Works out a SemVer version for any commit from the nearest release tag, so builds between
/// releases get versions too: a tagged commit gets the tag's version (<c>v1.2.0</c> gives
/// <c>1.2.0</c>); three commits later gives <c>1.2.1-alpha.3</c>; after a pre-release tag such
/// as <c>v2.0.0-rc.1</c>, two commits give <c>2.0.0-rc.1.2</c>; with no tag at all,
/// <c>0.0.1-alpha.N</c> for N commits. Sets <c>build_version</c>, <c>build_version_core</c>,
/// <c>build_prerelease</c>, <c>build_height</c> and <c>build_tag</c> (with the default prefix).
/// </summary>
/// <remarks>
/// The commit count needs the history, so a shallow clone is an error unless
/// <see cref="AllowShallow"/>; in GitHub Actions, check out with <c>fetch-depth: 0</c>.
/// A variable given with <c>--set</c> isn't overwritten.
/// </remarks>
[TaskDescription("Works out a SemVer version for any commit from the nearest release tag: v1.2.0 gives 1.2.0, and three commits later 1.2.1-alpha.3. Sets build_version, build_version_core, build_prerelease, build_height and build_tag.")]
public sealed class GitVersionTask : ITask, ISetsVariables
{
    private static readonly string[] VariableNames = ["version", "version_core", "prerelease", "height", "tag"];
    private static readonly Regex Identifiers = new(@"^[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public string Name => "git-version";

    /// <summary>The repository, relative to the working directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The repository, relative to the working directory. Defaults to the working directory.")]
    public InputString Directory { get; init; }

    /// <summary>What a release tag starts with; a digit must follow it. Defaults to <c>v</c>.</summary>
    [TaskInput(Description = "What a release tag starts with, followed by a version such as 1.2.0. Defaults to v. Other tags are ignored.")]
    public InputString TagPrefix { get; init; }

    /// <summary>What a commit after a release tag bumps: <c>patch</c> (default), <c>minor</c> or <c>major</c>.</summary>
    [TaskInput(Description = "What a commit after a release tag bumps: patch (the default), minor or major. 1.2.0 then gives 1.2.1, 1.3.0 or 2.0.0 as the core.")]
    public InputString Increment { get; init; }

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
        var options = new TaskOptions(context, "directory", "tagPrefix", "increment", "prereleaseLabel", "buildMetadata", "variablePrefix", "allowShallow");
        var repository = Path.Combine(context.Workflow.WorkingDirectory, options.Get("directory", Directory, "."));
        var prefix = options.Get("variablePrefix", VariablePrefix, "build_");
        var label = options.Get("prereleaseLabel", PrereleaseLabel, "alpha").Trim();
        var increment = options.Get("increment", Increment, "patch").Trim().ToLowerInvariant();
        var metadata = options.GetOptional("buildMetadata", BuildMetadata)?.Trim();
        var allowShallow = options.GetBool("allowShallow", AllowShallow);

        // An empty tag prefix is allowed (any version tag counts), so it's read without the "unset means default" rule.
        var tagPrefix = TagPrefix.IsSet || context.Inputs.ContainsKey("tagPrefix") ? options.GetOptional("tagPrefix", TagPrefix) ?? "" : "v";

        if (!Identifiers.IsMatch(label))
        {
            throw Fail(context, $"'prereleaseLabel' must be dot-separated letters, digits and hyphens, got '{label}'.");
        }

        if (metadata is not null && !Identifiers.IsMatch(metadata))
        {
            throw Fail(context, $"'buildMetadata' must be dot-separated letters, digits and hyphens, got '{metadata}'.");
        }

        if (increment is not ("patch" or "minor" or "major"))
        {
            throw Fail(context, $"'increment' must be patch, minor or major, got '{increment}'.");
        }

        var shallow = await GitAsync(context, repository, cancellationToken, "rev-parse", "--is-shallow-repository").ConfigureAwait(false);
        if (shallow == "true" && !allowShallow)
        {
            throw Fail(context,
                "the repository is a shallow clone, so the tags and commit count the version comes from may be missing. "
                + "Fetch the full history (in GitHub Actions, actions/checkout with fetch-depth: 0), or set 'allowShallow'.");
        }

        var (tag, baseVersion, height) = await NearestTagAsync(context, repository, tagPrefix, cancellationToken).ConfigureAwait(false);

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
            tag.Length == 0 ? $"no {tagPrefix}x.y.z tag; {height} commit(s)" : height == 0 ? $"tagged {tag}" : $"{height} commit(s) after {tag}");
    }

    /// <summary>The five variables, each starting with <c>variablePrefix</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        var prefix = VariablePrefix.IsSet ? VariablePrefix.Template! : inputs.GetValueOrDefault("variablePrefix") is { } input && !string.IsNullOrWhiteSpace(input) ? input : "build_";
        return VariableNames.Select(name => prefix + name);
    }

    // The tag on HEAD with the highest version; else the nearest one git describe finds; else none (0.0.0, counting every commit).
    private static async Task<(string Tag, SemVersion Version, int Height)> NearestTagAsync(
        StepContext context, string repository, string tagPrefix, CancellationToken cancellationToken)
    {
        var onHead = (await GitAsync(context, repository, cancellationToken, "tag", "--points-at", "HEAD").ConfigureAwait(false))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(tag => (Tag: tag, Version: ParseTag(tag, tagPrefix)))
            .Where(candidate => candidate.Version is not null)
            .OrderByDescending(candidate => candidate.Version!)
            .FirstOrDefault();
        if (onHead.Version is not null)
        {
            return (onHead.Tag, onHead.Version, 0);
        }

        var output = new StringBuilder();
        var exitCode = await ProcessRunner.RunAsync(
            context,
            "git",
            ["describe", "--tags", "--long", "--match", tagPrefix + "[0-9]*", "HEAD"],
            new ProcessRunOptions { CapturedOutput = output, LogStandardOutput = false, LogStandardError = false },
            cancellationToken,
            repository).ConfigureAwait(false);

        if (exitCode == 0)
        {
            // TAG-HEIGHT-gSHA, where the tag itself may contain hyphens.
            var described = output.ToString().Trim();
            var shaStart = described.LastIndexOf("-g", StringComparison.Ordinal);
            var heightStart = shaStart > 0 ? described.LastIndexOf('-', shaStart - 1) : -1;
            if (heightStart > 0 && int.TryParse(described.AsSpan(heightStart + 1, shaStart - heightStart - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var height))
            {
                var tag = described[..heightStart];
                var version = ParseTag(tag, tagPrefix)
                    ?? throw Fail(context, $"the nearest tag, '{tag}', starts with '{tagPrefix}' but isn't a version such as {tagPrefix}1.2.0. Rename it, or use another 'tagPrefix'.");
                return (tag, version, height);
            }

            throw Fail(context, $"couldn't read git describe's output: '{described}'.");
        }

        // No matching tag (git describe exits 128): count every commit from the start.
        var count = await GitAsync(context, repository, cancellationToken, "rev-list", "--count", "HEAD").ConfigureAwait(false);
        return ("", new SemVersion(0, 0, 0), int.Parse(count, NumberStyles.None, CultureInfo.InvariantCulture));
    }

    private static SemVersion? ParseTag(string tag, string tagPrefix) =>
        tag.Length > tagPrefix.Length && tag.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase)
            ? SemVersion.Parse(tag[tagPrefix.Length..])
            : null;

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

    private static LoomTaskException Fail(StepContext context, string message) => new($"Step '{context.DisplayName}': {message}");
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
