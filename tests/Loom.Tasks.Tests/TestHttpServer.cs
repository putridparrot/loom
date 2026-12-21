using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Loom.Tasks.Tests;

/// <summary>A local HTTP server answering each request (numbered from 1) as <c>respond</c> says, and recording each request's headers.</summary>
internal sealed class TestHttpServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Func<int, (int Status, string Body)> _respond;
    private int _requests;

    public TestHttpServer(Func<int, (int Status, string Body)> respond)
    {
        _respond = respond;
        Url = $"http://localhost:{FreePort()}/";
        _listener.Prefixes.Add(Url);
        _listener.Start();
        _ = ServeAsync();
    }

    public string Url { get; }

    public int Requests => Volatile.Read(ref _requests);

    /// <summary>The value of each request's <c>Authorization</c> header, in order.</summary>
    public List<string?> Authorization { get; } = [];

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        try
        {
            while (_listener.IsListening)
            {
                var context = await _listener.GetContextAsync();
                lock (Authorization)
                {
                    Authorization.Add(context.Request.Headers["Authorization"]);
                }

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
