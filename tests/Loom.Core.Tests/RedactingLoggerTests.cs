using Microsoft.Extensions.Logging;

namespace Loom.Core.Tests;

public class RedactingLoggerTests
{
    [Fact]
    public void Log_ReplacesASecretValueWithAsterisks()
    {
        var inner = new CapturingLogger();
        var logger = new RedactingLogger(inner, ["hunter2"]);

        logger.LogInformation("Connecting with password {Password}", "hunter2");

        Assert.Equal("Connecting with password ***", Assert.Single(inner.Messages));
    }

    [Fact]
    public void Log_ReplacesEveryOccurrenceAndEverySecret()
    {
        var inner = new CapturingLogger();
        var logger = new RedactingLogger(inner, ["hunter2", "abc123"]);

        logger.LogInformation("user=hunter2 password=hunter2 token=abc123");

        Assert.Equal("user=*** password=*** token=***", Assert.Single(inner.Messages));
    }

    [Fact]
    public void Log_LeavesMessagesWithoutSecretsUnchanged()
    {
        var inner = new CapturingLogger();
        var logger = new RedactingLogger(inner, ["hunter2"]);

        logger.LogInformation("nothing sensitive here");

        Assert.Equal("nothing sensitive here", Assert.Single(inner.Messages));
    }

    [Fact]
    public void Log_IgnoresEmptySecretValues()
    {
        var inner = new CapturingLogger();
        var logger = new RedactingLogger(inner, ["", "hunter2"]);

        logger.LogInformation("password hunter2");

        Assert.Equal("password ***", Assert.Single(inner.Messages));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Log_RedactsEachLineOfAMultiLineSecret(string newLine)
    {
        var inner = new CapturingLogger();
        var logger = new RedactingLogger(inner, [string.Join(newLine, "{", "  \"key\": \"MIIEvQ\"", "}")]);

        logger.LogInformation("{Line}", "  \"key\": \"MIIEvQ\"");
        logger.LogInformation("{Line}", "unrelated { braces }");

        Assert.Equal(["  ***", "unrelated { braces }"], inner.Messages);
    }
}
