using System.Net;
using System.Net.Sockets;
using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class WaitForHttpTaskTests
{
    [Fact]
    public async Task ExecuteAsync_WaitsUntilTheServerIsReady()
    {
        // Two "starting up" answers, then ready.
        using var server = new TestHttpServer(request => request <= 2 ? (503, "starting") : (200, "ok"));

        await new WaitForHttpTask { Url = server.Url, IntervalSeconds = 1, TimeoutSeconds = 30 }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(3, server.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_ChecksTheStatusAndTheBody()
    {
        using var server = new TestHttpServer(request => request == 1 ? (404, "status: starting") : (404, "status: healthy"));

        var context = NewContext(new()
        {
            ["url"] = server.Url,
            ["expectedStatus"] = "404",
            ["contains"] = "healthy",
            ["intervalSeconds"] = "1",
        });
        await new WaitForHttpTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(2, server.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_FailsWhenTheServerIsNeverReady()
    {
        using var server = new TestHttpServer(_ => (500, "broken"));

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new WaitForHttpTask { Url = server.Url, IntervalSeconds = 1, TimeoutSeconds = 2 }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("status 500", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_FailsWhenNothingIsListening()
    {
        var url = $"http://localhost:{TestHttpServer.FreePort()}/";

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new WaitForHttpTask { Url = url, IntervalSeconds = 1, TimeoutSeconds = 1 }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("wasn't ready", ex.Message);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://example.com/")]
    public async Task ExecuteAsync_RejectsANonHttpUrl(string url)
    {
        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new WaitForHttpTask { Url = url }.ExecuteAsync(NewContext(), CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_RejectsAZeroTimeout()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new WaitForHttpTask { Url = "http://localhost/", TimeoutSeconds = 0 }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("timeoutSeconds", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_StopsWhenCancelled()
    {
        using var server = new TestHttpServer(_ => (503, "starting"));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WaitForHttpTask { Url = server.Url, IntervalSeconds = 5, TimeoutSeconds = 60 }.ExecuteAsync(NewContext(), cancellation.Token));
    }

    private static StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "wait-for-http",
        Inputs = inputs ?? [],
    };
}
