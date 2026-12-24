using System.Xml;
using System.Xml.Linq;

namespace Loom.Core;

/// <summary>
/// The folders a .NET project's own files are in: its folder, and that of each project it
/// references, directly or not. Reads the project files' XML rather than evaluating them with
/// MSBuild, so it misses a reference that comes from an import.
/// </summary>
internal static class ProjectFolders
{
    /// <param name="projectFile">The project file's full path.</param>
    /// <param name="warnings">Gets a line for each reference that can't be worked out from the XML alone.</param>
    /// <exception cref="LoomException">The project file isn't there, or isn't a project.</exception>
    public static IReadOnlyList<string> Find(string projectFile, ICollection<string> warnings)
    {
        if (Path.GetExtension(projectFile).ToLowerInvariant() is ".sln" or ".slnx" or ".slnf")
        {
            throw new LoomException($"'{projectFile}' is a solution; name a project file, or use paths.");
        }

        if (!File.Exists(projectFile))
        {
            throw new LoomException($"project file not found: '{projectFile}'.");
        }

        var comparer = StringComparer.FromComparison(FileGlob.PathComparison);
        var seen = new HashSet<string>(comparer) { projectFile };
        var pending = new Queue<string>(seen);
        var folders = new List<string>();
        while (pending.TryDequeue(out var current))
        {
            var folder = Path.GetDirectoryName(current)!;
            folders.Add(folder);

            // A referenced project that isn't there still counts: deleting it is a change.
            if (!File.Exists(current))
            {
                continue;
            }

            foreach (var reference in References(current, folder, warnings).Where(seen.Add))
            {
                pending.Enqueue(reference);
            }
        }

        return folders.Distinct(comparer).ToList();
    }

    private static IEnumerable<string> References(string projectFile, string folder, ICollection<string> warnings)
    {
        XDocument project;
        try
        {
            project = XDocument.Load(projectFile);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            throw new LoomException($"can't read the project '{projectFile}': {ex.Message}");
        }

        var includes = project.Descendants()
            .Where(element => element.Name.LocalName == "ProjectReference")
            .SelectMany(element => ((string?)element.Attribute("Include") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        foreach (var include in includes)
        {
            var path = include
                .Replace("$(MSBuildThisFileDirectory)", folder + "/", StringComparison.OrdinalIgnoreCase)
                .Replace("$(MSBuildProjectDirectory)", folder, StringComparison.OrdinalIgnoreCase)
                .Replace('\\', '/');
            if (path.Contains("$(", StringComparison.Ordinal) || path.Contains("@(", StringComparison.Ordinal))
            {
                warnings.Add($"'{Path.GetFileName(projectFile)}' references '{include}', which only MSBuild can work out, so changes to it don't count; add it to the target's paths.");
                continue;
            }

            foreach (var file in FileGlob.Expand(folder, path))
            {
                yield return file;
            }
        }
    }
}
