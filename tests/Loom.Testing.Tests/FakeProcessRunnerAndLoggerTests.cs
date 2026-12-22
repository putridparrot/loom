using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Testing.Tests;

public class FakeProcessRunnerAndLoggerTests
{
    private static ProcessRequest Request(string fileName, params string[] arguments) =>
        new(fileName, arguments, ".", new ProcessRunOptions());

    [Fact]
    public async Task Unscripted_RequestsSucceedWithNoOutput()
    {
        var processes = new FakeProcessRunner();
        var logger = new RecordingLogger();

        Assert.Equal(0, await processes.RunAsync(Request("tool"), logger, CancellationToken.None));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task TheLastMatchingRuleWins()
    {
        var processes = new FakeProcessRunner().RespondToAll(exitCode: 1).RespondWhenArgument("ok", exitCode: 0);

        Assert.Equal(0, await processes.RunAsync(Request("tool", "ok"), new RecordingLogger(), CancellationToken.None));
        Assert.Equal(1, await processes.RunAsync(Request("tool", "other"), new RecordingLogger(), CancellationToken.None));
    }

    [Fact]
    public async Task Output_IsLoggedAndCapturedAsTheOptionsSay()
    {
        var processes = new FakeProcessRunner().RespondToAll(output: "one\r\ntwo\n", error: "careful");
        var logger = new RecordingLogger();
        var captured = new StringBuilder();
        var request = new ProcessRequest("tool", [], ".", new ProcessRunOptions { CapturedOutput = captured, LogStandardOutput = false });

        await processes.RunAsync(request, logger, CancellationToken.None);

        Assert.Equal($"one{Environment.NewLine}two{Environment.NewLine}", captured.ToString());
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(new LogEntry(LogLevel.Warning, "careful", null), entry);
    }

    [Fact]
    public async Task StandardErrorAsProgress_IsLoggedAsInformation()
    {
        var processes = new FakeProcessRunner().RespondToAll(error: "Step 1/3");
        var logger = new RecordingLogger();

        await processes.RunAsync(new ProcessRequest("docker", [], ".", new ProcessRunOptions { StandardErrorIsProgress = true }), logger, CancellationToken.None);

        Assert.Equal(["Step 1/3"], logger.MessagesAt(LogLevel.Information));
    }

    [Fact]
    public async Task Single_ExplainsWhenThereIsNotExactlyOneRequest()
    {
        var processes = new FakeProcessRunner();
        Assert.Equal("No process was run.", Assert.Throws<InvalidOperationException>(() => processes.Single).Message);

        await processes.RunAsync(Request("git", "fetch"), new RecordingLogger(), CancellationToken.None);
        await processes.RunAsync(Request("git", "pull"), new RecordingLogger(), CancellationToken.None);

        Assert.Equal("2 processes were run, not one: git fetch; git pull", Assert.Throws<InvalidOperationException>(() => processes.Single).Message);

        processes.ClearRequests();
        Assert.Empty(processes.Requests);
    }

    [Fact]
    public async Task ACancelledToken_IsHonoured() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new FakeProcessRunner().RunAsync(Request("tool"), new RecordingLogger(), new CancellationToken(canceled: true)));

    [Fact]
    public void TheLogger_DropsEntriesBelowItsMinimumLevel()
    {
        var logger = new RecordingLogger { MinimumLevel = LogLevel.Information };

        logger.LogDebug("hidden");
        logger.LogInformation("Shown {Value}", 42);

        Assert.Equal(["Shown 42"], logger.Messages);
        Assert.Equal("Shown 42", logger.Text);
        logger.Clear();
        Assert.Empty(logger.Entries);
    }
}
