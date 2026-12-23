namespace Loom.Core.Tests;

/// <summary><see cref="WorkflowContext.SetSecret"/>: a secret a step fetches, which the workflow never declared.</summary>
public class RuntimeSecretTests
{
    [Fact]
    public async Task SetSecret_SetsTheVariable_AndRedactsItFromThenOn()
    {
        var logger = new CapturingLogger();
        bool? isSecret = null;
        var workflow = new Workflow("test")
            .Step("fetch", context => context.Workflow.SetSecret("db_password", "pa55-from-vault"))
            .Step("use", context =>
            {
                isSecret = context.Workflow.IsSecret("DB_PASSWORD");
                context.Workflow.Logger.LogInformationMessage($"password is {context.Workflow.Variables["db_password"]}");
            })
            .Step("use $(db_password) in a name", _ => { });

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));

        Assert.True(isSecret);
        Assert.Contains(logger.Messages, m => m.Contains("password is ***"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("pa55-from-vault"));
    }

    [Fact]
    public async Task SetSecret_RedactsEachLineOfAMultiLineValue()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .Step("fetch", context => context.Workflow.SetSecret("key", "-----BEGIN KEY-----\nMIIBsecretline\n-----END KEY-----"))
            .Step("use", context => context.Workflow.Logger.LogInformationMessage("MIIBsecretline"));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));

        Assert.DoesNotContain(logger.Messages, m => m.Contains("MIIBsecretline"));
    }

    [Fact]
    public async Task SetSecret_IsExportedToCiAsASecret()
    {
        var workflow = new Workflow("test")
            .Step("fetch", context => context.Workflow.SetSecret("token", "t0ken-from-vault"))
            .ExportToCi("token");

        var console = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--ci", "azure"]), new CapturingLogger())));

        Assert.Contains("##vso[task.setvariable variable=token;issecret=true]t0ken-from-vault", console);
    }

    [Fact]
    public async Task SetSecret_RejectsAnEmptyName()
    {
        var workflow = new Workflow("test").Step("fetch", context => context.Workflow.SetSecret(" ", "x"));

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.NotEqual(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger())));
    }
}
