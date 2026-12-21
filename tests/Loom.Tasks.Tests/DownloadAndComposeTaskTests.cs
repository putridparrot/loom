using System.Security.Cryptography;
using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class DownloadAndComposeTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-download-tests-").FullName;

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

    private static string Sha256Of(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // ---- download-file ----

    [Fact]
    public async Task Download_WritesTheFileAndChecksItsHash()
    {
        using var server = new TestHttpServer(_ => (200, "tool contents"));

        await new DownloadFileTask { Url = server.Url, Output = "downloads/tool.bin", Sha256 = Sha256Of("tool contents").ToUpperInvariant() }
            .ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal("tool contents", await File.ReadAllTextAsync(Path.Combine(_root, "downloads", "tool.bin")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "downloads"), "*.loom-download"));
    }

    [Fact]
    public async Task Download_KeepsNothingWhenTheHashDoesNotMatch()
    {
        using var server = new TestHttpServer(_ => (200, "tampered"));

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new DownloadFileTask { Url = server.Url, Output = "tool.bin", Sha256 = Sha256Of("original") }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("not the expected", ex.Message);
        Assert.Empty(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task Download_FailsOnAnErrorStatus()
    {
        using var server = new TestHttpServer(_ => (404, "not found"));

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new DownloadFileTask { Url = server.Url, Output = "tool.bin" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("status 404", ex.Message);
        Assert.Empty(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task Download_SendsHeaders()
    {
        using var server = new TestHttpServer(_ => (200, "ok"));
        var context = NewContext(new() { ["url"] = server.Url, ["output"] = "f" });
        context.Workflow.Variables["token"] = "abc";

        await new DownloadFileTask { Headers = ["Authorization: Bearer $(token)"] }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(["Bearer abc"], server.Authorization);
    }

    [Fact]
    public async Task Download_RefusesToReplaceAFileWhenNotOverwriting()
    {
        using var server = new TestHttpServer(_ => (200, "new"));
        await File.WriteAllTextAsync(Path.Combine(_root, "f"), "old");

        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new DownloadFileTask { Url = server.Url, Output = "f", Overwrite = false }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Equal("old", await File.ReadAllTextAsync(Path.Combine(_root, "f")));
        Assert.Equal(0, server.Requests);
    }

    [Theory]
    [InlineData("ftp://example.com/f", null, "http or https")]
    [InlineData("http://localhost/f", "abc", "64 hex digits")]
    public async Task Download_ValidatesItsInputs(string url, string? sha256, string expected)
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new DownloadFileTask { Url = url, Output = "f", Sha256 = sha256 }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task Download_FailsWhenNothingIsListening()
    {
        var url = $"http://localhost:{TestHttpServer.FreePort()}/f";

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new DownloadFileTask { Url = url, Output = "f" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("failed", ex.Message);
    }

    // ---- docker-compose-up and docker-compose-down ----

    [Fact]
    public void ComposeUp_DetachesAndWaitsByDefault() =>
        Assert.Equal(["compose", "up", "--detach", "--wait"], new DockerComposeUpTask().BuildArguments(NewContext()));

    [Fact]
    public void ComposeUp_BuildsEveryOption()
    {
        var context = NewContext();
        context.Workflow.Variables["run"] = "42";

        var arguments = new DockerComposeUpTask
        {
            Files = ["compose.yaml", "compose.test.yaml"],
            ProjectName = "myapp-$(run)",
            Services = ["db", "cache"],
            Wait = false,
            Build = true,
        }.BuildArguments(context);

        Assert.Equal(
            ["compose", "--file", "compose.yaml", "--file", "compose.test.yaml", "--project-name", "myapp-42", "up", "--detach", "--build", "db", "cache"],
            arguments);
    }

    [Fact]
    public void ComposeDown_BuildsEveryOption()
    {
        var context = new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
            DisplayName = "down",
            Inputs = new Dictionary<string, string> { ["projectName"] = "myapp", ["volumes"] = "true", ["removeOrphans"] = "true" },
            ListInputs = new Dictionary<string, IReadOnlyList<string>> { ["file"] = ["compose.yaml"] },
        };

        Assert.Equal(
            ["compose", "--file", "compose.yaml", "--project-name", "myapp", "down", "--volumes", "--remove-orphans"],
            new DockerComposeDownTask().BuildArguments(context));
    }

    [Fact]
    public void ComposeUp_RejectsAnUnknownInput() =>
        Assert.Contains("files", Assert.Throws<LoomTaskException>(() => new DockerComposeUpTask().BuildArguments(NewContext(new() { ["files"] = "x" }))).Message);

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "step",
        Inputs = inputs ?? [],
    };
}
