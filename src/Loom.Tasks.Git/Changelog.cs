using System.Text.RegularExpressions;

namespace Loom.Tasks.Git;

/// <summary>Adds entries to the Unreleased section of a changelog, leaving everything else as it is.</summary>
internal static class Changelog
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private static readonly Regex Marker = new(@"^<!-- changelog-update: (?<commit>[0-9a-f]{7,64}) -->\s*$", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Unreleased = new(@"^##[ \t]+\[?unreleased\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Version = new(@"^##[ \t]+(?<bracket>\[)?v?\d+\.\d+", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Section = new(@"^#{1,2}[ \t]", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Group = new(@"^###[ \t]+(?<title>.*?)[ \t#]*$", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex LinkDefinition = new(@"^[ \t]*\[[^\]]+\]:[ \t]*\S", RegexOptions.CultureInvariant, Timeout);

    /// <summary>The commit the changelog was last updated at, or null.</summary>
    public static string? UpdatedAt(string text) =>
        text.ReplaceLineEndings("\n").Split('\n').Select(line => Marker.Match(line)).FirstOrDefault(match => match.Success)?.Groups["commit"].Value;

    /// <param name="groups">The headings the entries can go under, in the order to put new ones in.</param>
    /// <returns>The new text, and how many entries weren't there already.</returns>
    public static (string Text, int Added) Add(string text, string commit, IReadOnlyList<string> groups, IReadOnlyList<(string Group, string Entry)> entries)
    {
        var lineEnding = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = (text.Trim().Length == 0 ? "# Changelog\n" : text.ReplaceLineEndings("\n")).Split('\n').ToList();
        lines.RemoveAll(line => Marker.IsMatch(line));

        var start = Find(lines, 0, Unreleased);
        if (start < 0)
        {
            start = Find(lines, 0, Version);
            var bracketed = start >= 0 && Version.Match(lines[start]).Groups["bracket"].Success;
            if (start < 0)
            {
                start = End(lines, 0, lines.Count);
                lines.Insert(start++, "");
            }

            lines.InsertRange(start, [bracketed ? "## [Unreleased]" : "## Unreleased", ""]);
        }

        var added = 0;
        foreach (var (group, entry) in entries)
        {
            var next = Find(lines, start + 1, Section);
            var end = End(lines, start + 1, next < 0 ? lines.Count : next);
            var entryLines = entry.Split('\n');
            if (Enumerable.Range(start, end - start).Any(index => lines[index].Trim() == entryLines[0]))
            {
                continue;
            }

            added++;
            var headings = Headings(lines, start + 1, end);
            var heading = headings.FindIndex(found => found.Title.Equals(group, StringComparison.OrdinalIgnoreCase));
            if (heading >= 0)
            {
                var groupEnd = End(lines, headings[heading].Line + 1, heading + 1 < headings.Count ? headings[heading + 1].Line : end);
                lines.InsertRange(groupEnd, groupEnd == headings[heading].Line + 1 ? ["", .. entryLines] : entryLines);
                continue;
            }

            // Before the first heading that belongs after it, or at the end.
            var later = groups.Skip(groups.ToList().IndexOf(group) + 1).ToList();
            var before = headings.FindIndex(found => later.Contains(found.Title, StringComparer.OrdinalIgnoreCase));
            if (before >= 0)
            {
                lines.InsertRange(headings[before].Line, ["### " + group, "", .. entryLines, ""]);
            }
            else
            {
                lines.InsertRange(end, ["", "### " + group, "", .. entryLines]);
            }
        }

        lines.Insert(start, $"<!-- changelog-update: {commit} -->");
        for (var index = lines.Count - 1; index > start && lines[index].Length == 0; index--)
        {
            lines.RemoveAt(index);
        }

        // A new Unreleased section needs a blank line before what follows it.
        var following = Find(lines, start + 2, Section);
        if (following > 0 && lines[following - 1].Length > 0)
        {
            lines.Insert(following, "");
        }

        return (string.Join(lineEnding, lines) + lineEnding, added);
    }

    private static List<(string Title, int Line)> Headings(List<string> lines, int start, int end)
    {
        var headings = new List<(string, int)>();
        for (var line = Find(lines, start, Group); line >= 0 && line < end; line = Find(lines, line + 1, Group))
        {
            headings.Add((Group.Match(lines[line]).Groups["title"].Value, line));
        }

        return headings;
    }

    // The first line from start on that matches and isn't in a code block.
    private static int Find(List<string> lines, int start, Regex pattern)
    {
        string? fence = null;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].TrimStart();
            if (fence is not null)
            {
                fence = line.StartsWith(fence, StringComparison.Ordinal) ? null : fence;
            }
            else if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                fence = line[..3];
            }
            else if (index >= start && pattern.IsMatch(lines[index]))
            {
                return index;
            }
        }

        return -1;
    }

    // Where the text between two lines ends, before blank lines and the link definitions at the end of a file.
    private static int End(List<string> lines, int start, int end)
    {
        while (end > start && (string.IsNullOrWhiteSpace(lines[end - 1]) || LinkDefinition.IsMatch(lines[end - 1])))
        {
            end--;
        }

        return end;
    }
}
