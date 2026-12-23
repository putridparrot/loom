using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Loom.Tasks.DotNet;

/// <summary>Line and branch counts, and the rates they give.</summary>
internal readonly record struct CoverageCounts(int LinesCovered, int LinesValid, int BranchesCovered, int BranchesValid)
{
    public double LineRate => Rate(LinesCovered, LinesValid);

    public double BranchRate => Rate(BranchesCovered, BranchesValid);

    /// <summary>Line coverage as a percentage, e.g. 85.2.</summary>
    public double LinePercent => LineRate * 100;

    public CoverageCounts Add(CoverageCounts other) =>
        new(LinesCovered + other.LinesCovered, LinesValid + other.LinesValid, BranchesCovered + other.BranchesCovered, BranchesValid + other.BranchesValid);

    /// <summary>For the log, e.g. <c>85.2% of lines (1234 of 1448), 70.1% of branches (310 of 442)</c>.</summary>
    public string Describe() =>
        $"{Percent(LinesCovered, LinesValid)} of lines ({LinesCovered} of {LinesValid}), "
        + (BranchesValid > 0 ? $"{Percent(BranchesCovered, BranchesValid)} of branches ({BranchesCovered} of {BranchesValid})" : "no branches");

    /// <summary>
    /// One decimal place, rounded down, so <c>100%</c> means every line: 1447 of 1448 shows
    /// as 99.9%, not 100.0%.
    /// </summary>
    public static string Percent(int covered, int valid) =>
        (Math.Floor(Rate(covered, valid) * 1000) / 10).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static double Rate(int covered, int valid) => valid == 0 ? 1 : (double)covered / valid;
}

/// <summary>
/// Coverage read from one or more Cobertura files, as Coverlet and Microsoft's code coverage write
/// them, merged line by line: two test projects that both run a line count it once, covered if
/// either covered it. Adding up each file's totals instead would count it twice.
/// </summary>
internal sealed partial class CoberturaReport
{
    /// <summary>At most this many assemblies are listed in a summary; the total still counts all of them.</summary>
    public const int MaxListedPackages = 50;

    private readonly List<string> _sources = [];
    private readonly SortedDictionary<string, Package> _packages = new(StringComparer.Ordinal);

    public bool IsEmpty => _packages.Count == 0;

    /// <summary>The whole report's counts.</summary>
    public CoverageCounts Counts => _packages.Values.Aggregate(default(CoverageCounts), (total, package) => total.Add(package.Counts()));

    /// <summary>Each assembly's (package's) name and counts, by name.</summary>
    public IEnumerable<(string Name, CoverageCounts Counts)> Packages => _packages.Select(package => (package.Key, package.Value.Counts()));

    /// <summary>Merges a Cobertura file in, failing with an <see cref="XmlException"/> or <see cref="IOException"/> if it can't be read.</summary>
    public void Merge(string path)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
        XDocument document;
        using (var reader = XmlReader.Create(path, settings))
        {
            document = XDocument.Load(reader);
        }

        if (document.Root is not { Name.LocalName: "coverage" } root)
        {
            throw new XmlException("It isn't a Cobertura coverage report.");
        }

        foreach (var source in root.Elements("sources").Elements("source").Select(source => source.Value.Trim()))
        {
            if (source.Length > 0 && !_sources.Contains(source, StringComparer.Ordinal))
            {
                _sources.Add(source);
            }
        }

        foreach (var packageElement in root.Elements("packages").Elements("package"))
        {
            var packageName = (string?)packageElement.Attribute("name") ?? "";
            if (!_packages.TryGetValue(packageName, out var package))
            {
                _packages[packageName] = package = new Package();
            }

            foreach (var classElement in packageElement.Elements("classes").Elements("class"))
            {
                var key = ((string?)classElement.Attribute("name") ?? "", (string?)classElement.Attribute("filename") ?? "");
                if (!package.Classes.TryGetValue(key, out var @class))
                {
                    package.Classes[key] = @class = new Class(key.Item1, key.Item2);
                }

                @class.Complexity = Math.Max(@class.Complexity, Complexity(classElement));
                MergeLines(@class.Lines, classElement.Element("lines"));

                foreach (var methodElement in classElement.Elements("methods").Elements("method"))
                {
                    var methodKey = ((string?)methodElement.Attribute("name") ?? "", (string?)methodElement.Attribute("signature") ?? "");
                    if (!@class.Methods.TryGetValue(methodKey, out var method))
                    {
                        @class.Methods[methodKey] = method = new Method(methodKey.Item1, methodKey.Item2);
                    }

                    method.Complexity = Math.Max(method.Complexity, Complexity(methodElement));
                    MergeLines(method.Lines, methodElement.Element("lines"));
                }
            }
        }
    }

    /// <summary>Writes the merged report as a Cobertura file, creating its folder.</summary>
    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var writer = XmlWriter.Create(path, settings);

        var counts = Counts;
        writer.WriteStartDocument();
        writer.WriteStartElement("coverage");
        WriteRates(writer, counts);
        writer.WriteAttributeString("lines-covered", Number(counts.LinesCovered));
        writer.WriteAttributeString("lines-valid", Number(counts.LinesValid));
        writer.WriteAttributeString("branches-covered", Number(counts.BranchesCovered));
        writer.WriteAttributeString("branches-valid", Number(counts.BranchesValid));
        writer.WriteAttributeString("complexity", Number(_packages.Values.Sum(package => package.Complexity)));
        writer.WriteAttributeString("version", "1.9");
        writer.WriteAttributeString("timestamp", Number(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

        writer.WriteStartElement("sources");
        foreach (var source in _sources)
        {
            writer.WriteElementString("source", source);
        }

        writer.WriteEndElement();

        writer.WriteStartElement("packages");
        foreach (var (name, package) in _packages)
        {
            writer.WriteStartElement("package");
            writer.WriteAttributeString("name", name);
            WriteRates(writer, package.Counts());
            writer.WriteAttributeString("complexity", Number(package.Complexity));
            writer.WriteStartElement("classes");
            foreach (var @class in package.Classes.Values)
            {
                writer.WriteStartElement("class");
                writer.WriteAttributeString("name", @class.Name);
                writer.WriteAttributeString("filename", @class.FileName);
                WriteRates(writer, LineCounts(@class.Lines.Values));
                writer.WriteAttributeString("complexity", Number(@class.Complexity));
                writer.WriteStartElement("methods");
                foreach (var method in @class.Methods.Values)
                {
                    writer.WriteStartElement("method");
                    writer.WriteAttributeString("name", method.Name);
                    writer.WriteAttributeString("signature", method.Signature);
                    WriteRates(writer, LineCounts(method.Lines.Values));
                    writer.WriteAttributeString("complexity", Number(method.Complexity));
                    WriteLines(writer, method.Lines);
                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
                WriteLines(writer, @class.Lines);
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    /// <summary>A markdown table under <paramref name="title"/>: each assembly's line and branch coverage, then the total.</summary>
    public string ToMarkdown(string title)
    {
        var markdown = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"### Coverage: {Plain(title)}\n\n")
            .Append("| Assembly | Lines | Branches |\n")
            .Append("| --- | ---: | ---: |\n");

        var packages = Packages.ToList();
        foreach (var (name, counts) in packages.Take(MaxListedPackages))
        {
            markdown.Append(CultureInfo.InvariantCulture, $"| {Plain(name)} | {Cell(counts.LinesCovered, counts.LinesValid)} | {Cell(counts.BranchesCovered, counts.BranchesValid)} |\n");
        }

        if (packages.Count > MaxListedPackages)
        {
            markdown.Append(CultureInfo.InvariantCulture, $"| ...and {packages.Count - MaxListedPackages} more | | |\n");
        }

        var total = Counts;
        return markdown
            .Append(CultureInfo.InvariantCulture, $"| **Total** | **{Cell(total.LinesCovered, total.LinesValid)}** | **{Cell(total.BranchesCovered, total.BranchesValid)}** |\n")
            .ToString();
    }

    private static string Cell(int covered, int valid) =>
        valid == 0 ? "-" : $"{CoverageCounts.Percent(covered, valid)} ({covered} of {valid})";

    private static string Plain(string text) => text.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);

    private static int Complexity(XElement element) =>
        int.TryParse((string?)element.Attribute("complexity"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var complexity) ? complexity : 0;

    private static void MergeLines(SortedDictionary<int, Line> lines, XElement? element)
    {
        foreach (var lineElement in element?.Elements("line") ?? [])
        {
            if (!int.TryParse((string?)lineElement.Attribute("number"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                continue;
            }

            long.TryParse((string?)lineElement.Attribute("hits"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hits);
            var branch = string.Equals((string?)lineElement.Attribute("branch"), "true", StringComparison.OrdinalIgnoreCase);
            var (covered, total) = branch ? Conditions((string?)lineElement.Attribute("condition-coverage")) : (0, 0);

            if (!lines.TryGetValue(number, out var line))
            {
                lines[number] = line = new Line();
            }

            line.Merge(hits, branch, covered, total);
        }
    }

    /// <summary>The <c>(covered/total)</c> of a <c>condition-coverage</c> such as <c>66.66% (4/6)</c>.</summary>
    private static (int Covered, int Total) Conditions(string? conditionCoverage)
    {
        var match = conditionCoverage is null ? Match.Empty : ConditionPattern().Match(conditionCoverage);
        return match.Success
            ? (int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture))
            : (0, 0);
    }

    [GeneratedRegex(@"\((\d{1,9})/(\d{1,9})\)")]
    private static partial Regex ConditionPattern();

    private static CoverageCounts LineCounts(IEnumerable<Line> lines)
    {
        int linesCovered = 0, linesValid = 0, branchesCovered = 0, branchesValid = 0;
        foreach (var line in lines)
        {
            linesValid++;
            linesCovered += line.Hits > 0 ? 1 : 0;
            branchesValid += line.ConditionsTotal;
            branchesCovered += line.ConditionsCovered;
        }

        return new CoverageCounts(linesCovered, linesValid, branchesCovered, branchesValid);
    }

    private static void WriteRates(XmlWriter writer, CoverageCounts counts)
    {
        writer.WriteAttributeString("line-rate", counts.LineRate.ToString("0.####", CultureInfo.InvariantCulture));
        writer.WriteAttributeString("branch-rate", counts.BranchRate.ToString("0.####", CultureInfo.InvariantCulture));
    }

    private static void WriteLines(XmlWriter writer, SortedDictionary<int, Line> lines)
    {
        writer.WriteStartElement("lines");
        foreach (var (number, line) in lines)
        {
            writer.WriteStartElement("line");
            writer.WriteAttributeString("number", Number(number));
            writer.WriteAttributeString("hits", Number(line.Hits));
            writer.WriteAttributeString("branch", line.Branch ? "True" : "False");
            if (line.Branch && line.ConditionsTotal > 0)
            {
                writer.WriteAttributeString(
                    "condition-coverage",
                    $"{CoverageCounts.Percent(line.ConditionsCovered, line.ConditionsTotal)} ({Number(line.ConditionsCovered)}/{Number(line.ConditionsTotal)})");
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed class Package
    {
        public SortedDictionary<(string Name, string FileName), Class> Classes { get; } = new();

        public int Complexity => Classes.Values.Sum(@class => @class.Complexity);

        /// <summary>
        /// Lines counted once per source file, so a line that two classes list, such as a lambda's
        /// in its compiler-generated class, isn't counted twice.
        /// </summary>
        public CoverageCounts Counts()
        {
            var lines = new Dictionary<(string FileName, int Number), Line>();
            foreach (var @class in Classes.Values)
            {
                foreach (var (number, line) in @class.Lines)
                {
                    if (!lines.TryGetValue((@class.FileName, number), out var merged))
                    {
                        lines[(@class.FileName, number)] = merged = new Line();
                    }

                    merged.Merge(line.Hits, line.Branch, line.ConditionsCovered, line.ConditionsTotal);
                }
            }

            return LineCounts(lines.Values);
        }
    }

    private sealed class Class(string name, string fileName)
    {
        public string Name { get; } = name;

        public string FileName { get; } = fileName;

        public int Complexity { get; set; }

        public SortedDictionary<int, Line> Lines { get; } = [];

        public SortedDictionary<(string Name, string Signature), Method> Methods { get; } = new();
    }

    private sealed class Method(string name, string signature)
    {
        public string Name { get; } = name;

        public string Signature { get; } = signature;

        public int Complexity { get; set; }

        public SortedDictionary<int, Line> Lines { get; } = [];
    }

    /// <summary>
    /// One line's hits, added up across reports, and its branch conditions: the most any one report
    /// covered, since reports don't say which conditions they covered.
    /// </summary>
    private sealed class Line
    {
        public long Hits { get; private set; }

        public bool Branch { get; private set; }

        public int ConditionsCovered { get; private set; }

        public int ConditionsTotal { get; private set; }

        public void Merge(long hits, bool branch, int covered, int total)
        {
            Hits += hits;
            Branch |= branch;
            ConditionsTotal = Math.Max(ConditionsTotal, total);
            ConditionsCovered = Math.Min(Math.Max(ConditionsCovered, covered), ConditionsTotal);
        }
    }
}
