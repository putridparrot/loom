using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class HttpRequestTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-http-request-tests-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ExecuteAsync_PostsAJsonBodyWithHeaders()
    {
        using var server = new TestHttpServer(_ => (200, "ok"));
        var context = NewContext();
        context.Workflow.Variables["version"] = "1.2.3";

        await new HttpRequestTask
        {
            Url = server.Url + "hooks/abc",
            Body = """{ "text": "Released $(version)" }""",
            Headers = ["Authorization: Bearer token-1", "X-Custom: yes"],
        }.ExecuteAsync(context, CancellationToken.None);

        var request = Assert.Single(server.Received);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/hooks/abc", request.PathAndQuery);
        Assert.Equal("""{ "text": "Released 1.2.3" }""", request.Body);
        Assert.Equal("application/json", request.Headers["Content-Type"]);
        Assert.Equal("Bearer token-1", request.Headers["Authorization"]);
        Assert.Equal("yes", request.Headers["X-Custom"]);
    }

    [Fact]
    public async Task ExecuteAsync_GetsWithoutABodyAndCapturesTheResponse()
    {
        using var server = new TestHttpServer(_ => (200, """{ "state": "ready" }"""));
        var context = NewContext(new()
        {
            ["url"] = server.Url + "status?id=7",
            ["captureBodyAs"] = "response",
            ["captureStatusAs"] = "status",
        });

        await new HttpRequestTask().ExecuteAsync(context, CancellationToken.None);

        var request = Assert.Single(server.Received);
        Assert.Equal("GET", request.Method);
        Assert.Equal("/status?id=7", request.PathAndQuery);
        Assert.Equal("""{ "state": "ready" }""", context.Workflow.Variables["response"]);
        Assert.Equal("200", context.Workflow.Variables["status"]);
    }

    [Fact]
    public async Task ExecuteAsync_SendsABodyFileWithItsContentTypeAndMethod()
    {
        using var server = new TestHttpServer(_ => (204, ""));
        Write("payload.xml", "<deploy />");

        await new HttpRequestTask { Url = server.Url, Method = "put", BodyFile = "payload.xml", ContentType = "application/xml" }
            .ExecuteAsync(NewContext(), CancellationToken.None);

        var request = Assert.Single(server.Received);
        Assert.Equal("PUT", request.Method);
        Assert.Equal("<deploy />", request.Body);
        Assert.Equal("application/xml", request.Headers["Content-Type"]);
    }

    [Fact]
    public async Task ExecuteAsync_FailsOnAnUnexpectedStatusQuotingTheResponse()
    {
        using var server = new TestHttpServer(_ => (400, "invalid_payload"));
        var context = NewContext();

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = server.Url, Body = "{}", CaptureStatusAs = "status" }.ExecuteAsync(context, CancellationToken.None));

        Assert.Contains("answered 400", ex.Message);
        Assert.Contains("not a 2xx status", ex.Message);
        Assert.Contains("invalid_payload", ex.Message);
        Assert.Equal("400", context.Workflow.Variables["status"]);
    }

    [Fact]
    public async Task ExecuteAsync_AcceptsTheExpectedStatuses()
    {
        using var server = new TestHttpServer(_ => (404, "gone"));

        await new HttpRequestTask { Url = server.Url, Method = "DELETE", ExpectedStatus = [204, 404] }.ExecuteAsync(NewContext(), CancellationToken.None);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = server.Url, ExpectedStatus = [200] }.ExecuteAsync(NewContext(), CancellationToken.None));
        Assert.Contains("not 200", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_TakesExpectedStatusesFromJsonStyleInputs()
    {
        using var server = new TestHttpServer(_ => (202, ""));

        await new HttpRequestTask().ExecuteAsync(NewContext(new() { ["url"] = server.Url, ["expectedStatus"] = "201, 202" }), CancellationToken.None);

        Assert.Single(server.Received);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotQuoteASecretResponse()
    {
        using var server = new TestHttpServer(_ => (500, "the-secret-reply"));
        var harness = new Loom.Testing.TaskHarness().WithSecret("reply").InDirectory(_root);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            harness.RunAsync(new HttpRequestTask { Url = server.Url, CaptureBodyAs = "reply" }));

        Assert.Contains("answered 500", ex.Message);
        Assert.DoesNotContain("the-secret-reply", ex.Message);
        Assert.Equal("the-secret-reply", harness.Variables["reply"]);
    }

    [Fact]
    public async Task ExecuteAsync_TimesOut()
    {
        using var server = new TestHttpServer(_ =>
        {
            Thread.Sleep(3000);
            return (200, "late");
        });

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = server.Url, TimeoutSeconds = 1 }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("took longer than 1s", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsAConnectionFailure()
    {
        var url = $"http://localhost:{TestHttpServer.FreePort()}/";

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = url }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("failed", ex.Message);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://example.com/file")]
    public async Task ExecuteAsync_RejectsAUrlThatIsNotHttp(string url)
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = url }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("http or https", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsAMalformedHeaderWithoutQuotingIt()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = "http://localhost/", Headers = ["no-colon-secret-value"] }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("Name: value", ex.Message);
        Assert.DoesNotContain("secret-value", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_SendsTheContentTypeOnlyThroughContentType()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = "http://localhost/", Body = "x", Headers = ["Content-Type: text/plain"] }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("contentType", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsABodyAndABodyFileTogether()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = "http://localhost/", Body = "a", BodyFile = "b.json" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("not both", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_FailsForAMissingBodyFile()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new HttpRequestTask { Url = "http://localhost/", BodyFile = "missing.json" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("doesn't exist", ex.Message);
    }

    [Fact]
    public void VariablesSet_AreTheCaptures()
    {
        Assert.Equal(["body", "code"], new HttpRequestTask { CaptureBodyAs = "body", CaptureStatusAs = "code" }.VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(["code"], new HttpRequestTask().VariablesSet(new Dictionary<string, string> { ["captureStatusAs"] = "code" }));
    }

    private void Write(string relative, string content) => File.WriteAllText(Path.Combine(_root, relative), content);

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "http-request",
        Inputs = inputs ?? [],
    };
}
