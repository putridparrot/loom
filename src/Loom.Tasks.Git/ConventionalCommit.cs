using System.Text.RegularExpressions;

namespace Loom.Tasks.Git;

/// <summary>A commit message in the form <c>type(scope)!: subject</c>, from conventionalcommits.org.</summary>
/// <param name="BreakingNote">What follows <c>BREAKING CHANGE:</c> in the message, on one line.</param>
internal sealed record ConventionalCommit(string Type, string? Scope, bool IsBreaking, string Subject, string? BreakingNote = null)
{
    // Azure DevOps puts its own words before a squashed pull request's title.
    private static readonly Regex Header = new(
        @"^(?:Merged PR \d+: )?(?<type>[A-Za-z][A-Za-z0-9_-]*)(?:\((?<scope>[^()]+)\))?(?<breaking>!)?: +(?<subject>\S.*)$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex BreakingFooter = new(
        @"^BREAKING[ -]CHANGE: *(?<note>\S.*(?:\n(?![ \t]*$|[A-Za-z-]+: ).+)*)",
        RegexOptions.CultureInvariant | RegexOptions.Multiline,
        TimeSpan.FromSeconds(1));

    // What git, GitHub and Azure DevOps write themselves, and the marks git rebase --autosquash looks for.
    private static readonly Regex Generated = new(
        @"^(?:Merge (?:pull request |(?:remote-tracking )?branch(?:es)? |tags? |commits? )|Merged PR \d+: |(?:Revert|Reapply) ""|(?:fixup|squash|amend)! )",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>Null when the first line isn't in this form.</summary>
    public static ConventionalCommit? Parse(string message)
    {
        var match = Header.Match(FirstLine(message));
        var breaking = BreakingFooter.Match(message.ReplaceLineEndings("\n"));
        return match.Success
            ? new ConventionalCommit(
                match.Groups["type"].Value,
                match.Groups["scope"].Success ? match.Groups["scope"].Value.Trim() : null,
                match.Groups["breaking"].Success || breaking.Success,
                match.Groups["subject"].Value,
                breaking.Success ? string.Join(' ', breaking.Groups["note"].Value.Split('\n', StringSplitOptions.TrimEntries)) : null)
            : null;
    }

    /// <summary>Whether a tool wrote the message, or it's for a commit that will be folded into another.</summary>
    public static bool IsGenerated(string message) => Generated.IsMatch(FirstLine(message));

    public static string FirstLine(string message) => message.TrimStart().Split('\n', 2)[0].TrimEnd();
}
