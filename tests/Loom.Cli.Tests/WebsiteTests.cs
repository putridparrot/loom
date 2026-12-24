using System.Net;
using System.Text.RegularExpressions;

namespace Loom.Cli.Tests;

public class WebsiteTests
{
    [Fact]
    public void TheWebsitesExamples_AreTheFilesInSamples()
    {
        var root = RepositoryPaths.Root();
        var page = File.ReadAllText(Path.Combine(root, "site", "index.html")).ReplaceLineEndings("\n");
        var shown = Regex.Matches(page, "<pre[^>]* data-sample=\"([^\"]+)\">(.*?)</pre>", RegexOptions.Singleline)
            .ToDictionary(match => match.Groups[1].Value, match => WebUtility.HtmlDecode(Regex.Replace(match.Groups[2].Value, "<[^>]+>", "")));
        var samples = Directory.GetFiles(Path.Combine(root, "samples", "website"))
            .ToDictionary(file => Path.GetFileName(file), file => File.ReadAllText(file).ReplaceLineEndings("\n").TrimEnd());

        Assert.Equal(samples.Keys.Order(), shown.Keys.Order());
        Assert.All(samples, sample => Assert.Equal(sample.Value, shown[sample.Key]));
    }
}
