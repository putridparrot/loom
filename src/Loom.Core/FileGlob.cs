using Microsoft.Extensions.FileSystemGlobbing;

namespace Loom.Core;

/// <summary>
/// Finds files by glob pattern, for tasks that work on sets of files (copy, delete, zip) and for
/// inline steps. Patterns are relative to a base directory: <c>*</c> matches within a folder,
/// <c>**</c> across folders, and a pattern starting with <c>!</c> excludes what it matches, e.g.
/// <c>["**/*.nupkg", "!**/*.symbols.nupkg"]</c>.
/// </summary>
public static class FileGlob
{
    /// <summary>How paths compare on this file system: ignoring case on Windows and macOS.</summary>
    internal static StringComparison PathComparison { get; } = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// Expands one path that may contain wildcards, absolute or relative to <paramref name="baseDirectory"/>,
    /// e.g. <c>artifacts/*.nupkg</c> or <c>C:/out/**/*.zip</c>, into full paths in ordinal order. A path
    /// without wildcards is returned as is (made absolute), whether or not it exists.
    /// </summary>
    public static IReadOnlyList<string> Expand(string baseDirectory, string pathPattern)
    {
        var full = Path.GetFullPath(Path.Combine(baseDirectory, pathPattern));
        var segments = full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var firstWildcard = Array.FindIndex(segments, segment => segment.IndexOfAny(['*', '?']) >= 0);
        if (firstWildcard < 0)
        {
            return [full];
        }

        var directory = string.Join(Path.DirectorySeparatorChar, segments[..firstWildcard]) + Path.DirectorySeparatorChar;
        var pattern = string.Join('/', segments[firstWildcard..]);
        return Directory.Exists(directory)
            ? Match(directory, [pattern]).Select(path => Path.Combine(directory, path)).ToList()
            : [];
    }

    /// <summary>
    /// The files under <paramref name="baseDirectory"/> matching <paramref name="patterns"/>, as paths
    /// relative to it, in ordinal order. With only exclude patterns, everything else matches.
    /// </summary>
    /// <exception cref="LoomTaskException">The base directory doesn't exist, or a pattern is absolute or leaves it.</exception>
    public static IReadOnlyList<string> Match(string baseDirectory, IEnumerable<string> patterns)
    {
        if (!Directory.Exists(baseDirectory))
        {
            throw new LoomTaskException($"Directory not found: '{baseDirectory}'.");
        }

        return NewMatcher(baseDirectory, patterns).GetResultsInFullPath(baseDirectory)
            .Select(path => Path.GetRelativePath(baseDirectory, path))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The first of <paramref name="files"/>, paths relative to <paramref name="baseDirectory"/> that
    /// needn't exist, that <paramref name="patterns"/> match by the same rules as <see cref="Match"/>; null when none does.
    /// </summary>
    internal static string? FirstMatch(string baseDirectory, IEnumerable<string> patterns, IEnumerable<string> files) =>
        Matching(baseDirectory, patterns, files).FirstOrDefault();

    /// <summary>Like <see cref="FirstMatch"/>, every one that matches.</summary>
    internal static IEnumerable<string> Matching(string baseDirectory, IEnumerable<string> patterns, IEnumerable<string> files)
    {
        var matcher = NewMatcher(baseDirectory, patterns);
        return files.Where(file => matcher.Match(baseDirectory, file).HasMatches);
    }

    private static Matcher NewMatcher(string baseDirectory, IEnumerable<string> patterns)
    {
        // Matching follows the file system: case-insensitive on Windows and macOS.
        var matcher = new Matcher(PathComparison);
        var hasInclude = false;

        foreach (var raw in patterns)
        {
            var exclude = raw.StartsWith('!');
            var pattern = (exclude ? raw[1..] : raw).Trim();
            if (pattern.Length == 0)
            {
                continue;
            }

            if (Path.IsPathRooted(pattern) || pattern.Split('/', '\\').Contains(".."))
            {
                throw new LoomTaskException($"File pattern '{raw}' must be relative to '{baseDirectory}' and stay inside it.");
            }

            if (exclude)
            {
                matcher.AddExclude(pattern);
            }
            else
            {
                matcher.AddInclude(pattern);
                hasInclude = true;
            }
        }

        if (!hasInclude)
        {
            matcher.AddInclude("**/*");
        }

        return matcher;
    }
}
