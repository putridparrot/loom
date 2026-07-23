namespace Loom.Core.Tests;

public class AzureDevOpsLoggingTests
{
    [Fact]
    public async Task LogIssue_WritesAVsoLoggingCommand()
    {
        var output = await ConsoleCapture.CaptureAsync(() =>
        {
            AzureDevOpsLogging.LogIssue("error", "build failed");
            return Task.CompletedTask;
        });

        Assert.Contains("##vso[task.logissue type=error]build failed", output);
    }

    [Fact]
    public async Task LogIssue_EscapesSpecialCharacters()
    {
        var output = await ConsoleCapture.CaptureAsync(() =>
        {
            AzureDevOpsLogging.LogIssue("warning", "100% done; [ok]\nnext");
            return Task.CompletedTask;
        });

        Assert.Contains("100%AZP25% done%3B [ok%5D%0Anext", output);
    }

    [Fact]
    public void IsRunningInAzureDevOps_ReflectsTfBuildEnvironmentVariable()
    {
        var original = Environment.GetEnvironmentVariable("TF_BUILD");
        try
        {
            Environment.SetEnvironmentVariable("TF_BUILD", "True");
            Assert.True(AzureDevOpsLogging.IsRunningInAzureDevOps);

            Environment.SetEnvironmentVariable("TF_BUILD", null);
            Assert.False(AzureDevOpsLogging.IsRunningInAzureDevOps);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TF_BUILD", original);
        }
    }
}
