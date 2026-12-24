using System.Globalization;
using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Git;

/// <summary>The release tags and commits before HEAD, for the tasks that work from them.</summary>
internal static class ReleaseHistory
{
    /// <summary>Fails in a shallow clone, where tags and commits may be missing.</summary>
    public static async Task RequireFullAsync(StepContext context, string repository, string needs, CancellationToken cancellationToken)
    {
        if (await GitAsync(context, repository, cancellationToken, "rev-parse", "--is-shallow-repository").ConfigureAwait(false) == "true")
        {
            throw Fail(context,
                $"the repository is a shallow clone, so {needs} may be missing. "
                + "Fetch the full history (in GitHub Actions, actions/checkout with fetch-depth: 0), or set 'allowShallow'.");
        }
    }

    /// <summary>The tag on HEAD with the highest version; else the nearest one git describe finds; else none (0.0.0, counting every commit).</summary>
    public static async Task<(string Tag, SemVersion Version, int Height)> NearestTagAsync(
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

    /// <summary>An empty prefix is allowed (any version tag counts), so it's read without the "unset means default" rule.</summary>
    public static string TagPrefix(StepContext context, TaskOptions options, InputString property) =>
        property.IsSet || context.Inputs.ContainsKey("tagPrefix") ? options.GetOptional("tagPrefix", property) ?? "" : "v";

    private static SemVersion? ParseTag(string tag, string tagPrefix) =>
        tag.Length > tagPrefix.Length && tag.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase)
            ? SemVersion.Parse(tag[tagPrefix.Length..])
            : null;

    public static async Task<string> GitAsync(StepContext context, string repository, CancellationToken cancellationToken, params string[] arguments)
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

    public static LoomTaskException Fail(StepContext context, string message) => new($"Step '{context.DisplayName}': {message}");
}

/// <summary>Where a repository is, and which of its files a task was asked to go by.</summary>
internal sealed class CommitScope
{
    private readonly FileScope? _files;
    private readonly string _root;

    private CommitScope(FileScope? files, string root) => (_files, _root) = (files, root);

    /// <summary>False when no paths or projects were given, so every commit counts.</summary>
    public bool IsLimited => _files is not null;

    public static async Task<CommitScope> CreateAsync(
        StepContext context, string repository, IReadOnlyList<string> paths, IReadOnlyList<string> projects, CancellationToken cancellationToken)
    {
        FileScope? files = null;
        if (paths.Count > 0 || projects.Count > 0)
        {
            var warnings = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                files = FileScope.Create(context.Workflow.WorkingDirectory, paths, projects, warnings);

                // A pattern that isn't allowed would otherwise only fail once there are commits.
                files.Matching([]);
            }
            catch (LoomException ex)
            {
                throw ReleaseHistory.Fail(context, ex.Message);
            }

            foreach (var warning in warnings)
            {
                context.Workflow.Logger.LogWarning("{Warning}", warning);
            }
        }

        // Ends with a slash, or is empty at the root. Unlike the root's path, it's plain ASCII.
        var toRoot = await ReleaseHistory.GitAsync(context, repository, cancellationToken, "rev-parse", "--show-cdup").ConfigureAwait(false);
        return new CommitScope(files, Path.GetFullPath(Path.Combine(repository, toRoot)));
    }

    /// <summary>The files a commit changed, as full paths.</summary>
    public IEnumerable<string> FilesOf(LoggedCommit commit) => commit.Files.Select(file => Path.GetFullPath(Path.Combine(_root, file)));

    /// <summary>Whether the commit changed a file it's about.</summary>
    public bool Includes(LoggedCommit commit) => _files is null || _files.Matching(FilesOf(commit)).Count > 0;
}
