using System.Text;
using System.Text.RegularExpressions;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Reads one version's section from a changelog in the Keep a Changelog style and sets
/// <c>release_version</c>, <c>release_date</c> and <c>release_notes</c> (with the default prefix):
/// the latest released version, or the one given in <see cref="Version"/>, which fails when the
/// changelog has no section for it, so a release can't go out without its notes.
/// </summary>
/// <remarks>
/// A version's section starts at a level-two heading such as <c>## 1.2.3</c>,
/// <c>## [1.2.3] - 2024-01-31</c> or <c>## v1.2.3 (2024-01-31)</c>, and runs to the next level-one
/// or level-two heading. <c>## Unreleased</c> (or <c>## [Unreleased]</c>) is skipped unless asked
/// for. Headings inside code blocks don't count, and the link definitions Keep a Changelog puts
/// at the end of the file aren't part of the last section's notes.
/// </remarks>
[TaskDescription("Reads a version's notes from a Keep a Changelog style CHANGELOG.md: sets release_version, release_date and release_notes for the latest release, or for the version given, failing when it has no section.")]
public sealed class ReleaseNotesTask : ITask, ISetsVariables
{
    private static readonly string[] VariableNames = ["version", "date", "notes"];

    private static readonly Regex VersionHeading = new(
        @"^##[ \t]+\[?(?<version>unreleased|v?\d+(?:\.\d+){1,3}(?:[-+][0-9A-Za-z.+-]*)?)\]?(?:[ \t]*[-–—]?[ \t]*\(?(?<date>\d{4}-\d{2}-\d{2})\)?)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex SectionBoundary = new(@"^#{1,2}[ \t]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex LinkDefinition = new(@"^[ \t]*\[[^\]]+\]:[ \t]*\S", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public string Name => "release-notes";

    /// <summary>The changelog, relative to the working directory. Defaults to <c>CHANGELOG.md</c>.</summary>
    [TaskInput(Description = "The changelog, relative to the working directory. Defaults to CHANGELOG.md.")]
    public InputString File { get; init; }

    /// <summary>
    /// The version to read, e.g. <c>$(git_version)</c>; a leading <c>v</c> is ignored, and
    /// <c>Unreleased</c> reads that section. Fails when the changelog has no section for it.
    /// Unset or empty reads the latest released version.
    /// </summary>
    [TaskInput(Description = "The version to read, e.g. $(git_version), failing when the changelog has no section for it; a leading v is ignored and Unreleased reads that section. Unset or empty reads the latest release.")]
    public InputString Version { get; init; }

    /// <summary>Starts every variable's name. Defaults to <c>release_</c>.</summary>
    [TaskInput(Description = "What every variable's name starts with. Defaults to release_.")]
    public InputString VariablePrefix { get; init; }

    /// <summary>A file to write the notes to as well, e.g. for <c>gh release create --notes-file</c>.</summary>
    [TaskInput(Description = "A file to write the notes to as well, relative to the working directory, e.g. for gh release create --notes-file.")]
    public InputString NotesFile { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "file", "version", "variablePrefix", "notesFile");
        var file = options.Get("file", File, "CHANGELOG.md");
        var wanted = options.GetOptional("version", Version)?.Trim();
        var prefix = options.Get("variablePrefix", VariablePrefix, "release_");
        var notesFile = options.GetOptional("notesFile", NotesFile);

        var path = FilePaths.Resolve(context, file);
        if (!System.IO.File.Exists(path))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': changelog '{file}' doesn't exist.");
        }

        var sections = Parse(await System.IO.File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        var section = wanted is null
            ? sections.FirstOrDefault(candidate => !candidate.IsUnreleased)
                ?? throw new LoomTaskException($"Step '{context.DisplayName}': '{file}' has no released version: no heading like '## 1.2.3' or '## [1.2.3] - 2024-01-31'.")
            : sections.FirstOrDefault(candidate => string.Equals(WithoutV(candidate.Version), WithoutV(wanted), StringComparison.OrdinalIgnoreCase))
                ?? throw new LoomTaskException(
                    $"Step '{context.DisplayName}': '{file}' has no section for version '{wanted}'. "
                    + (sections.Count == 0 ? "It has no version headings at all." : $"Its versions: {string.Join(", ", sections.Take(5).Select(found => found.Version))}{(sections.Count > 5 ? ", ..." : "")}."));

        var notes = section.Notes;
        Set(context, prefix + "version", WithoutV(section.Version));
        Set(context, prefix + "date", section.Date);
        Set(context, prefix + "notes", notes);

        if (notesFile is not null)
        {
            var notesPath = FilePaths.Resolve(context, notesFile);
            Directory.CreateDirectory(Path.GetDirectoryName(notesPath)!);
            await System.IO.File.WriteAllTextAsync(notesPath, notes.Length > 0 ? notes + "\n" : "", new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        }

        if (notes.Length == 0)
        {
            context.Workflow.Logger.LogWarning("The section for {Version} in '{File}' has no notes", section.Version, file);
        }

        context.Workflow.Logger.LogInformation(
            "Release {Version}{Date} from '{File}': {Lines} line(s) of notes",
            WithoutV(section.Version),
            section.Date.Length > 0 ? $" ({section.Date})" : "",
            file,
            notes.Length == 0 ? 0 : notes.Count(character => character == '\n') + 1);
    }

    /// <summary>The three variables, each starting with <c>variablePrefix</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        var prefix = VariablePrefix.IsSet ? VariablePrefix.Template! : inputs.GetValueOrDefault("variablePrefix") is { } input && !string.IsNullOrWhiteSpace(input) ? input : "release_";
        return VariableNames.Select(name => prefix + name);
    }

    internal sealed record Section(string Version, string Date, string Notes)
    {
        public bool IsUnreleased => Version.Equals("unreleased", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Every version section, in the order they appear (newest first, by convention).</summary>
    internal static IReadOnlyList<Section> Parse(string text)
    {
        var sections = new List<Section>();
        string? version = null;
        var date = "";
        var lines = new List<string>();
        string? fence = null;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.TrimStart();

            if (fence is not null)
            {
                if (trimmed.StartsWith(fence, StringComparison.Ordinal))
                {
                    fence = null;
                }
            }
            else if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                fence = trimmed[..3];
            }
            else if (SectionBoundary.IsMatch(line))
            {
                Close();
                var heading = VersionHeading.Match(line);
                if (heading.Success)
                {
                    version = heading.Groups["version"].Value;
                    date = heading.Groups["date"].Value;
                }

                continue;
            }

            if (version is not null)
            {
                lines.Add(line);
            }
        }

        Close();
        return sections;

        void Close()
        {
            if (version is not null)
            {
                sections.Add(new Section(version, date, Notes(lines)));
            }

            version = null;
            date = "";
            lines.Clear();
        }
    }

    // The section's lines without blank lines around them or link definitions at the end.
    private static string Notes(List<string> lines)
    {
        var end = lines.Count;
        while (end > 0 && (string.IsNullOrWhiteSpace(lines[end - 1]) || LinkDefinition.IsMatch(lines[end - 1])))
        {
            end--;
        }

        var start = 0;
        while (start < end && string.IsNullOrWhiteSpace(lines[start]))
        {
            start++;
        }

        return string.Join('\n', lines.Skip(start).Take(end - start));
    }

    private static string WithoutV(string version) =>
        version.Length > 1 && version[0] is 'v' or 'V' && char.IsAsciiDigit(version[1]) ? version[1..] : version;

    private static void Set(StepContext context, string name, string value)
    {
        if (!context.Workflow.VariableOverrides.ContainsKey(name))
        {
            context.Workflow.Variables[name] = value;
        }
    }
}
