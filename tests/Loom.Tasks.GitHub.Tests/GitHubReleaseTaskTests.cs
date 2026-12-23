using System.Net;
using System.Text;
using System.Text.Json;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.GitHub.Tests;

public class GitHubReleaseTaskTests : IDisposable
{
    private const string Releases = "/repos/owner/repo/releases";
    private const string Uploads = "https://uploads.test/repos/owner/repo/releases/7/assets";

    private static readonly string Created = """
        { "id": 7, "html_url": "https://github.test/owner/repo/releases/tag/v1.0.0",
          "upload_url": "https://uploads.test/repos/owner/repo/releases/7/assets{?name,label}", "assets": [] }
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("loom-github-tests-").FullName;
    private readonly FakeGitHub _github = new();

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
    public async Task ExecuteAsync_CreatesAReleaseAndUploadsAssets()
    {
        Write("artifacts/app.zip", "zip bytes");
        Write("artifacts/app.zip.sha256", "hash");
        _github.Respond("GET", Releases, 200, "[]");
        _github.Respond("POST", Releases, 201, Created);
        _github.Respond("POST", Uploads, 201, "{}");
        var context = NewContext();
        context.Workflow.Variables["release_notes"] = "- A change.";

        await NewTask(new()
        {
            Tag = "v1.0.0",
            Target = "abc123",
            Notes = "$(release_notes)",
            Prerelease = true,
            From = "artifacts",
            Files = ["*"],
            Repository = "owner/repo",
            Token = "secret-token",
            CaptureUrlAs = "release_url",
        }).ExecuteAsync(context, CancellationToken.None);

        var create = _github.Single("POST", Releases);
        Assert.Equal("v1.0.0", create.Json.GetProperty("tag_name").GetString());
        Assert.Equal("abc123", create.Json.GetProperty("target_commitish").GetString());
        Assert.Equal("v1.0.0", create.Json.GetProperty("name").GetString());
        Assert.Equal("- A change.", create.Json.GetProperty("body").GetString());
        Assert.False(create.Json.GetProperty("draft").GetBoolean());
        Assert.True(create.Json.GetProperty("prerelease").GetBoolean());
        Assert.False(create.Json.GetProperty("generate_release_notes").GetBoolean());

        var uploads = _github.All("POST", Uploads);
        Assert.Equal(["name=app.zip", "name=app.zip.sha256"], uploads.Select(upload => upload.Query).Order());
        Assert.Equal("zip bytes", uploads.Single(upload => upload.Query == "name=app.zip").Body);
        Assert.All(uploads, upload => Assert.Equal("application/octet-stream", upload.ContentType));

        Assert.All(_github.Requests, request =>
        {
            Assert.Equal("Bearer secret-token", request.Authorization);
            Assert.StartsWith("Loom", request.UserAgent);
        });
        Assert.Equal("https://github.test/owner/repo/releases/tag/v1.0.0", context.Workflow.Variables["release_url"]);
    }

    [Fact]
    public async Task ExecuteAsync_DefaultsFromGitHubActionsEnvironment()
    {
        _github.Respond("GET", "/api/v3/repos/acme/tool/releases", 200, "[]");
        _github.Respond("POST", "/api/v3/repos/acme/tool/releases", 201, Created);
        var environment = new Dictionary<string, string>
        {
            ["GITHUB_REPOSITORY"] = "acme/tool",
            ["GITHUB_API_URL"] = "https://ghe.test/api/v3",
            ["GH_TOKEN"] = "from-gh-token",
        };

        await NewTask(new() { Tag = "v1.0.0" }, environment).ExecuteAsync(NewContext(), CancellationToken.None);

        var create = _github.Single("POST", "/api/v3/repos/acme/tool/releases");
        Assert.Equal("ghe.test", create.Host);
        Assert.Equal("Bearer from-gh-token", create.Authorization);
    }

    [Fact]
    public async Task ExecuteAsync_ReadsNotesFromAFileAndAsksForGeneratedNotes()
    {
        Write("artifacts/notes.md", "From the changelog.\n");
        _github.Respond("GET", Releases, 200, "[]");
        _github.Respond("POST", Releases, 201, Created);

        await NewTask(new() { Tag = "v1.0.0", Title = "Release 1.0", NotesFile = "artifacts/notes.md", GenerateNotes = true, Repository = "owner/repo", Token = "t" })
            .ExecuteAsync(NewContext(), CancellationToken.None);

        var create = _github.Single("POST", Releases).Json;
        Assert.Equal("Release 1.0", create.GetProperty("name").GetString());
        Assert.Equal("From the changelog.\n", create.GetProperty("body").GetString());
        Assert.True(create.GetProperty("generate_release_notes").GetBoolean());
    }

    [Fact]
    public async Task ExecuteAsync_FailsWhenTheReleaseExists()
    {
        _github.Respond("GET", Releases, 200, """[{ "id": 7, "tag_name": "v1.0.0", "html_url": "https://github.test/r/7" }]""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v1.0.0", Repository = "owner/repo", Token = "t" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("already exists: https://github.test/r/7", ex.Message);
        Assert.Contains("allowExisting", ex.Message);
        Assert.DoesNotContain(_github.Requests, request => request.Method != "GET");
    }

    [Fact]
    public async Task ExecuteAsync_FindsAnOlderReleaseByTag()
    {
        _github.Respond("GET", Releases, 200, "[]");
        _github.Respond("GET", Releases + "/tags/v0.1.0", 200, """{ "id": 3, "tag_name": "v0.1.0", "html_url": "https://github.test/r/3" }""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v0.1.0", Repository = "owner/repo", Token = "t" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_UpdatesAnExistingDraftAndReplacesAssetsWithTheSameName()
    {
        Write("app.zip", "new");
        _github.Respond("GET", Releases, 200, """
            [{ "id": 7, "tag_name": "v1.0.0", "draft": true, "html_url": "https://github.test/r/7",
               "upload_url": "https://uploads.test/repos/owner/repo/releases/7/assets{?name,label}",
               "assets": [ { "id": 41, "name": "app.zip" }, { "id": 42, "name": "other.txt" } ] }]
            """);
        _github.Respond("PATCH", Releases + "/7", 200, """
            { "id": 7, "html_url": "https://github.test/r/7",
              "upload_url": "https://uploads.test/repos/owner/repo/releases/7/assets{?name,label}",
              "assets": [ { "id": 41, "name": "app.zip" }, { "id": 42, "name": "other.txt" } ] }
            """);
        _github.Respond("DELETE", Releases + "/assets/41", 204, "");
        _github.Respond("POST", Uploads, 201, "{}");

        await NewTask(new() { Tag = "v1.0.0", Notes = "Updated.", Files = ["app.zip"], AllowExisting = true, Repository = "owner/repo", Token = "t" })
            .ExecuteAsync(NewContext(), CancellationToken.None);

        var update = _github.Single("PATCH", Releases + "/7").Json;
        Assert.Equal("Updated.", update.GetProperty("body").GetString());
        Assert.False(update.TryGetProperty("draft", out _));      // unset leaves the draft a draft
        Assert.False(update.TryGetProperty("prerelease", out _));
        Assert.Single(_github.All("DELETE", Releases + "/assets/41"));
        Assert.Empty(_github.All("DELETE", Releases + "/assets/42"));
        Assert.Equal("name=app.zip", _github.Single("POST", Uploads).Query);
        Assert.Empty(_github.All("POST", Releases));
    }

    [Fact]
    public async Task ExecuteAsync_ChecksFilesBeforeSendingAnything()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v1.0.0", Files = ["*.zip"], Repository = "owner/repo", Token = "t" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("no files match", ex.Message);
        Assert.Empty(_github.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsTwoAssetsWithTheSameName()
    {
        Write("linux/app.zip", "a");
        Write("windows/app.zip", "b");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v1.0.0", Files = ["**/*.zip"], Repository = "owner/repo", Token = "t" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("'app.zip'", ex.Message);
        Assert.Empty(_github.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_QuotesGitHubsErrorWithoutTheToken()
    {
        _github.Respond("GET", Releases, 200, "[]");
        _github.Respond("POST", Releases, 422, """{ "message": "Validation Failed", "errors": [ { "resource": "Release", "field": "tag_name", "code": "invalid" } ] }""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "bad tag", Repository = "owner/repo", Token = "secret-token" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("422", ex.Message);
        Assert.Contains("Validation Failed (tag_name invalid)", ex.Message);
        Assert.DoesNotContain("secret-token", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_HintsAtPermissionsWhenForbidden()
    {
        _github.Respond("GET", Releases, 403, """{ "message": "Resource not accessible by integration" }""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v1.0.0", Repository = "owner/repo", Token = "t" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("Resource not accessible by integration", ex.Message);
        Assert.Contains("contents: write", ex.Message);
    }

    [Theory]
    [InlineData("repo")]
    [InlineData("owner/repo/extra")]
    [InlineData("owner/")]
    [InlineData("own er/repo")]
    public async Task ExecuteAsync_RejectsARepositoryThatIsNotOwnerSlashName(string repository)
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v1.0.0", Repository = repository, Token = "t" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("owner/name", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_RequiresARepositoryAndAToken()
    {
        var noRepository = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v1.0.0", Token = "t" }).ExecuteAsync(NewContext(), CancellationToken.None));
        var noToken = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v1.0.0", Repository = "owner/repo" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("GITHUB_REPOSITORY", noRepository.Message);
        Assert.Contains("GITHUB_TOKEN", noToken.Message);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsNotesAndANotesFileTogether()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            NewTask(new() { Tag = "v1.0.0", Notes = "a", NotesFile = "b.md", Repository = "owner/repo", Token = "t" }).ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("not both", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_TakesJsonStyleInputs()
    {
        _github.Respond("GET", Releases, 200, "[]");
        _github.Respond("POST", Releases, 201, Created);
        var context = NewContext(new()
        {
            ["tag"] = "v1.0.0",
            ["draft"] = "true",
            ["repository"] = "owner/repo",
            ["token"] = "t",
            ["captureUrlAs"] = "url",
        });

        await NewTask(new()).ExecuteAsync(context, CancellationToken.None);

        Assert.True(_github.Single("POST", Releases).Json.GetProperty("draft").GetBoolean());
        Assert.Equal("https://github.test/owner/repo/releases/tag/v1.0.0", context.Workflow.Variables["url"]);
    }

    [Fact]
    public void VariablesSet_IsTheCapturedUrl()
    {
        Assert.Equal(["url"], new GitHubReleaseTask { CaptureUrlAs = "url" }.VariablesSet(new Dictionary<string, string>()));
        Assert.Empty(new GitHubReleaseTask().VariablesSet(new Dictionary<string, string>()));
    }

    // Copies the options onto a task wired to the fake, with an empty environment unless one is given.
    private GitHubReleaseTask NewTask(GitHubReleaseTask options, Dictionary<string, string>? environment = null) => new()
    {
        Tag = options.Tag,
        Target = options.Target,
        Title = options.Title,
        Notes = options.Notes,
        NotesFile = options.NotesFile,
        GenerateNotes = options.GenerateNotes,
        Draft = options.Draft,
        Prerelease = options.Prerelease,
        From = options.From,
        Files = options.Files,
        AllowExisting = options.AllowExisting,
        Repository = options.Repository,
        Token = options.Token,
        ApiUrl = options.ApiUrl,
        CaptureUrlAs = options.CaptureUrlAs,
        Handler = _github,
        GetEnvironmentVariable = name => environment?.GetValueOrDefault(name),
    };

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "github-release",
        Inputs = inputs ?? new Dictionary<string, string>(),
    };

    /// <summary>Answers each request by method and path (or full address without the query), recording what was sent.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, (int Status, string Body)> _responses = [];

        public List<Recorded> Requests { get; } = [];

        public void Respond(string method, string pathOrUrl, int status, string body) => _responses[$"{method} {pathOrUrl}"] = (status, body);

        public Recorded Single(string method, string pathOrUrl) => Assert.Single(All(method, pathOrUrl));

        public List<Recorded> All(string method, string pathOrUrl) =>
            Requests.Where(request => request.Method == method && (request.Path == pathOrUrl || request.Address == pathOrUrl)).ToList();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var recorded = new Recorded(
                request.Method.Method,
                uri.Host,
                uri.AbsolutePath,
                uri.GetLeftPart(UriPartial.Path),
                uri.Query.TrimStart('?'),
                request.Headers.Authorization?.ToString(),
                request.Headers.UserAgent.ToString(),
                request.Content?.Headers.ContentType?.MediaType,
                body);
            Requests.Add(recorded);

            var (status, reply) = _responses.TryGetValue($"{recorded.Method} {recorded.Path}", out var byPath) ? byPath
                : _responses.TryGetValue($"{recorded.Method} {recorded.Address}", out var byAddress) ? byAddress
                : (404, """{ "message": "Not Found" }""");
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    private sealed record Recorded(string Method, string Host, string Path, string Address, string Query, string? Authorization, string UserAgent, string? ContentType, string Body)
    {
        public JsonElement Json => JsonDocument.Parse(Body).RootElement;
    }
}
