namespace Loom.Core;

/// <summary>
/// The files that belong to a part of a repository, by the rules of <see cref="TargetBuilder.Paths"/> and
/// <see cref="TargetBuilder.Project"/>, for a task that works on one project of several.
/// </summary>
public sealed class FileScope
{
    private readonly string _workingDirectory;
    private readonly IReadOnlyList<string> _patterns;
    private readonly IReadOnlyList<string> _folders;

    private FileScope(string workingDirectory, IReadOnlyList<string> patterns, IReadOnlyList<string> folders) =>
        (_workingDirectory, _patterns, _folders) = (workingDirectory, patterns, folders);

    /// <param name="workingDirectory">What the patterns and project files are relative to.</param>
    /// <param name="patterns">File patterns; one starting with <c>!</c> excludes, from the projects' folders too.</param>
    /// <param name="projects">.NET project files. Each one's folder counts, and that of every project it references.</param>
    /// <param name="warnings">Gets what couldn't be worked out, such as a project reference that needs MSBuild.</param>
    /// <exception cref="LoomException">A project file can't be read.</exception>
    public static FileScope Create(string workingDirectory, IEnumerable<string> patterns, IEnumerable<string> projects, ICollection<string> warnings)
    {
        var root = Path.GetFullPath(workingDirectory);
        return new FileScope(root, patterns.ToList(), projects.SelectMany(project => ProjectFolders.Find(Path.GetFullPath(project, root), warnings)).ToList());
    }

    /// <summary>
    /// Those of <paramref name="files"/> that belong, each once, relative to the working directory with forward
    /// slashes. The files can be absolute or relative to it, and needn't exist.
    /// </summary>
    public IReadOnlyList<string> Matching(IEnumerable<string> files) =>
        Matching(_workingDirectory, _patterns, _folders,
            files.Select(file => ChangedFiles.RelativePath(_workingDirectory, Path.GetFullPath(file, _workingDirectory))).ToList())
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>The same for paths that are already relative, with forward slashes; one can be listed twice.</summary>
    internal static IEnumerable<string> Matching(string workingDirectory, IReadOnlyList<string> patterns, IReadOnlyList<string> folders, IReadOnlyList<string> files)
    {
        // Only excludes means "everything else", unless there are folders for them to exclude from.
        var inside = files.Where(file => !IsOutside(file)).ToList();
        var excludes = patterns.Where(pattern => pattern.StartsWith('!')).ToList();
        var matchesByItself = patterns.Count > excludes.Count || (patterns.Count > 0 && folders.Count == 0);
        var matches = matchesByItself ? FileGlob.Matching(workingDirectory, patterns, inside) : [];
        if (folders.Count == 0)
        {
            return matches;
        }

        var prefixes = folders.Select(folder => Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar).ToList();
        var inFolders = files
            .Where(file => Path.GetFullPath(file, Path.GetFullPath(workingDirectory)) is var full && prefixes.Any(prefix => full.StartsWith(prefix, FileGlob.PathComparison)))
            .ToList();

        // A pattern can't match a file outside the working directory, so it can't exclude one either.
        return matches.Concat(excludes.Count == 0
            ? inFolders
            : inFolders.Where(IsOutside).Concat(FileGlob.Matching(workingDirectory, excludes, inFolders.Where(file => !IsOutside(file)))));
    }

    private static bool IsOutside(string file) => file.StartsWith("../", StringComparison.Ordinal);
}
