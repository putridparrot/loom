namespace Loom.Core.Tests;

public class CommandLineTokenizerTests
{
    [Fact]
    public void Split_SplitsOnWhitespace()
    {
        var result = CommandLineTokenizer.Split("upgrade myrelease ./chart --install");

        Assert.Equal(["upgrade", "myrelease", "./chart", "--install"], result);
    }

    [Fact]
    public void Split_CollapsesRepeatedWhitespace()
    {
        var result = CommandLineTokenizer.Split("build   .   --tag  x");

        Assert.Equal(["build", ".", "--tag", "x"], result);
    }

    [Fact]
    public void Split_KeepsAQuotedSegmentAsOneArgument()
    {
        var result = CommandLineTokenizer.Split("--set \"image.tag=1.2.3 rc1\" --install");

        Assert.Equal(["--set", "image.tag=1.2.3 rc1", "--install"], result);
    }

    [Fact]
    public void Split_TrimsLeadingAndTrailingWhitespace()
    {
        var result = CommandLineTokenizer.Split("   version --short   ");

        Assert.Equal(["version", "--short"], result);
    }

    [Fact]
    public void Split_ReturnsEmptyForBlankInput()
    {
        Assert.Empty(CommandLineTokenizer.Split(""));
        Assert.Empty(CommandLineTokenizer.Split("   "));
    }

    [Fact]
    public void Split_AllowsAQuotedSegmentToTouchAnUnquotedOne()
    {
        var result = CommandLineTokenizer.Split("--tag=\"my app\"");

        Assert.Equal(["--tag=my app"], result);
    }
}
