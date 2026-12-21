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
        using var server = new TestServer(request => request <= 2 ? (503, "starting") : (200, "ok"));

        await new WaitForHttpTask { Url = server.Url, IntervalSeconds = 1, TimeoutSeconds = 30 }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(3, server.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_ChecksTheStatusAndTheBody()
    {
        using var server = new TestServer(request => request == 1 ? (404, "status: starting") : (404, "status: healthy"));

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
        using var server = new TestServer(_ => (500, "broken"));

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new WaitForHttpTask { Url = server.Url, IntervalSeconds = 1, TimeoutSeconds = 2 }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("status 500", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_FailsWhenNothingIsListening()
    {
        var url = $"http://localhost:{FreePort()}/";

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
        using var server = new TestServer(_ => (503, "starting"));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WaitForHttpTask { Url = server.Url, IntervalSeconds = 5, TimeoutSeconds = 60 }.ExecuteAsync(NewContext(), cancellation.Token));
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "wait-for-http",
        Inputs = inputs ?? [],
    };

    /// <summary>A local HTTP server answering each request (numbered from 1) as <paramref name="respond"/> says.</summary>
    private sealed class TestServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Func<int, (int Status, string Body)> _respond;
        private int _requests;

        public TestServer(Func<int, (int Status, string Body)> respond)
        {
            _respond = respond;
            Url = $"http://localhost:{FreePort()}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = ServeAsync();
        }

        public string Url { get; }

        public int Requests => Volatile.Read(ref _requests);

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            try
            {
                while (_listener.IsListening)
                {
                    var context = await _listener.GetContextAsync();
                    var (status, body) = _respond(Interlocked.Increment(ref _requests));
                    var bytes = Encoding.UTF8.GetBytes(body);
                    context.Response.StatusCode = status;
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes);
                    context.Response.Close();
                }
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                // Closed.
            }
        }
    }
}
