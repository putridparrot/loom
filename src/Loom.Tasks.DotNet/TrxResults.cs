using System.Globalization;
using System.Text;
using System.Xml;

namespace Loom.Tasks.DotNet;

/// <summary>The counts and failed tests in one or more VSTest <c>.trx</c> result files.</summary>
internal sealed record TrxResults(int Total, int Passed, int Failed, int Skipped, IReadOnlyList<string> FailedTests)
{
    /// <summary>At most this many failed tests are named in a summary; the count still says how many.</summary>
    public const int MaxNamedFailures = 20;

    public static TrxResults Empty { get; } = new(0, 0, 0, 0, []);

    public TrxResults Add(TrxResults other) =>
        new(Total + other.Total, Passed + other.Passed, Failed + other.Failed, Skipped + other.Skipped, [.. FailedTests, .. other.FailedTests]);

    /// <summary>Reads a <c>.trx</c> file, failing with an <see cref="XmlException"/> or <see cref="IOException"/> if it can't.</summary>
    public static TrxResults Read(string path)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
        using var reader = XmlReader.Create(path, settings);

        int total = 0, passed = 0, failed = 0, skipped = 0;
        var failedTests = new List<string>();
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.LocalName == "Counters")
            {
                total = Count(reader, "total");
                passed = Count(reader, "passed");
                failed = Count(reader, "failed") + Count(reader, "error") + Count(reader, "timeout") + Count(reader, "aborted");
                skipped = Count(reader, "notExecuted");
            }
            else if (reader.LocalName == "UnitTestResult"
                && string.Equals(reader.GetAttribute("outcome"), "Failed", StringComparison.OrdinalIgnoreCase)
                && reader.GetAttribute("testName") is { Length: > 0 } name)
            {
                failedTests.Add(name);
            }
        }

        return new TrxResults(total, passed, failed, skipped, failedTests);
    }

    /// <summary>One line for the log, e.g. <c>120 passed, 2 failed, 3 skipped (125 in all)</c>.</summary>
    public string Describe() => $"{Passed} passed, {Failed} failed, {Skipped} skipped ({Total} in all)";

    /// <summary>A markdown table of the counts under <paramref name="title"/>, then the failed tests' names.</summary>
    public string ToMarkdown(string title)
    {
        var markdown = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"### {(Failed > 0 ? "❌" : "✅")} {Plain(title)}\n\n")
            .Append("| Passed | Failed | Skipped | Total |\n")
            .Append("| ---: | ---: | ---: | ---: |\n")
            .Append(CultureInfo.InvariantCulture, $"| {Passed} | {Failed} | {Skipped} | {Total} |\n");

        if (FailedTests.Count > 0)
        {
            markdown.Append("\nFailed:\n\n");
            foreach (var name in FailedTests.Take(MaxNamedFailures))
            {
                markdown.Append(CultureInfo.InvariantCulture, $"- `{name.Replace('`', '\'').ReplaceLineEndings(" ")}`\n");
            }

            if (FailedTests.Count > MaxNamedFailures)
            {
                markdown.Append(CultureInfo.InvariantCulture, $"- ...and {FailedTests.Count - MaxNamedFailures} more\n");
            }
        }

        return markdown.ToString();
    }

    private static int Count(XmlReader reader, string attribute) =>
        int.TryParse(reader.GetAttribute(attribute), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;

    private static string Plain(string text) => text.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);
}
