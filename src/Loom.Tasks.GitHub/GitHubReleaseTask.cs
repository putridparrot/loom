using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.GitHub;

/// <summary>
/// Creates a GitHub release for a tag and uploads files to it as assets, through GitHub's REST
/// API. In GitHub Actions the repository, API address and token default to the ones the run has.
/// Inputs and files are checked before anything is sent, so a mistake doesn't leave a
/// half-made release. A release that already exists for the tag is an error unless
/// <see cref="AllowExisting"/>, which updates it and replaces assets with the same names, so a
/// failed run can be run again.
/// </summary>
[TaskDescription("Creates a GitHub release for a tag and uploads files as its assets. In GitHub Actions, the repository and token default to the run's own. An existing release for the tag is an error unless allowExisting.")]
public sealed class GitHubReleaseTask : ITask, ISetsVariables
{
    private const string DefaultApiUrl = "https://api.github.com";

    public string Name => "github-release";

    /// <summary>The release's tag, e.g. <c>v$(release_version)</c>. GitHub creates the tag when it doesn't exist yet. Required.</summary>
    [TaskInput(Required = true, Description = "The release's tag, e.g. v$(release_version). GitHub creates the tag, at target, when it doesn't exist yet.")]
    public InputString Tag { get; init; }

    /// <summary>The commit or branch a new tag is made at. Defaults to the repository's default branch.</summary>
    [TaskInput(Description = "The commit or branch a new tag is made at, e.g. $(git_commit). Defaults to the repository's default branch; ignored when the tag exists.")]
    public InputString Target { get; init; }

    /// <summary>The release's title. Defaults to the tag.</summary>
    [TaskInput(Description = "The release's title. Defaults to the tag.")]
    public InputString Title { get; init; }

    /// <summary>The release's description (Markdown), e.g. <c>$(release_notes)</c>. Not with <see cref="NotesFile"/>.</summary>
    [TaskInput(Description = "The release's description, in Markdown, e.g. $(release_notes). Not with notesFile.")]
    public InputString Notes { get; init; }

    /// <summary>A file holding the release's description, relative to the working directory. Not with <see cref="Notes"/>.</summary>
    [TaskInput(Description = "A file holding the release's description, relative to the working directory, e.g. the notesFile of release-notes. Not with notes.")]
    public InputString NotesFile { get; init; }

    /// <summary>Have GitHub write the description from the pull requests since the last release, after any notes given. Only when creating.</summary>
    [TaskInput(Description = "Have GitHub write release notes from the pull requests since the previous release, after any notes given. Only when the release is created.")]
    public bool? GenerateNotes { get; init; }

    /// <summary>Make the release a draft, which only people with write access see. Defaults to false; when updating, unset leaves it as it is.</summary>
    [TaskInput(Description = "Make the release a draft. Defaults to false; when updating an existing release, unset leaves it as it is.")]
    public bool? Draft { get; init; }

    /// <summary>Mark the release a pre-release. Defaults to false; when updating, unset leaves it as it is.</summary>
    [TaskInput(Description = "Mark the release as a pre-release. Defaults to false; when updating an existing release, unset leaves it as it is.")]
    public bool? Prerelease { get; init; }

    /// <summary>The directory <see cref="Files"/> are relative to. Defaults to the working directory.</summary>
    [TaskInput(Description = "The directory the file patterns are relative to. Defaults to the working directory.")]
    public InputString From { get; init; }

    /// <summary>Glob patterns for files to upload as assets, each named by its file name; <c>!</c> excludes.</summary>
    [TaskInput(Description = "Glob patterns for files to upload as assets, each named by its file name; a pattern starting with ! excludes. Patterns that match nothing are an error.")]
    public IReadOnlyList<InputString>? Files { get; init; }

    /// <summary>Update a release that already exists for the tag, replacing assets with the same names, rather than fail. Defaults to false.</summary>
    [TaskInput(Description = "Update a release that already exists for the tag, replacing assets with the same names, rather than fail. Defaults to false.")]
    public bool? AllowExisting { get; init; }

    /// <summary><c>owner/name</c>. Defaults to <c>GITHUB_REPOSITORY</c>, which GitHub Actions sets.</summary>
    [TaskInput(Description = "The repository, as owner/name. Defaults to GITHUB_REPOSITORY, which GitHub Actions sets.")]
    public InputString Repository { get; init; }

    /// <summary>A token allowed to write the repository's contents. Defaults to <c>GITHUB_TOKEN</c>, then <c>GH_TOKEN</c>.</summary>
    [TaskInput(Description = "A token allowed to write the repository's contents; use a secret. Defaults to the GITHUB_TOKEN environment variable, then GH_TOKEN.")]
    public InputString Token { get; init; }

    /// <summary>The REST API's address. Defaults to <c>GITHUB_API_URL</c>, then <c>https://api.github.com</c>.</summary>
    [TaskInput(Description = "The REST API's address, for GitHub Enterprise Server. Defaults to GITHUB_API_URL, which GitHub Actions sets, then https://api.github.com.")]
    public InputString ApiUrl { get; init; }

    /// <summary>A variable to store the release's web address in.</summary>
    [TaskInput(Description = "A variable to store the release's web address in, e.g. for a notification.")]
    public InputString CaptureUrlAs { get; init; }

    /// <summary>For tests: the handler requests go through. Null uses the network.</summary>
    internal HttpMessageHandler? Handler { get; init; }

    /// <summary>For tests: where the defaults' environment variables are read from.</summary>
    internal Func<string, string?> GetEnvironmentVariable { get; init; } = Environment.GetEnvironmentVariable;

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(
            context, "tag", "target", "title", "notes", "notesFile", "generateNotes", "draft", "prerelease",
            "from", "files", "allowExisting", "repository", "token", "apiUrl", "captureUrlAs");

        var tag = options.GetRequired("tag", Tag);
        var target = options.GetOptional("target", Target);
        var title = options.GetOptional("title", Title) ?? tag;
        var notes = options.GetOptional("notes", Notes);
        var notesFile = options.GetOptional("notesFile", NotesFile);
        var generateNotes = options.GetBool("generateNotes", GenerateNotes);
        var draft = options.GetOptionalBool("draft", Draft);
        var prerelease = options.GetOptionalBool("prerelease", Prerelease);
        var allowExisting = options.GetBool("allowExisting", AllowExisting);
        var captureUrlAs = options.GetOptional("captureUrlAs", CaptureUrlAs);

        var repository = options.GetOptional("repository", Repository) ?? FromEnvironment("GITHUB_REPOSITORY")
            ?? throw Fail(context, "no repository: give 'repository' as owner/name (in GitHub Actions it defaults to GITHUB_REPOSITORY).");
        var parts = repository.Trim().Split('/');
        if (parts.Length != 2 || parts.Any(part => part.Length == 0 || part.Any(char.IsWhiteSpace)))
        {
            throw Fail(context, $"'repository' must be owner/name, got '{repository}'.");
        }

        var apiUrl = (options.GetOptional("apiUrl", ApiUrl) ?? FromEnvironment("GITHUB_API_URL") ?? DefaultApiUrl).TrimEnd('/');
        if (!Uri.TryCreate(apiUrl, UriKind.Absolute, out var apiUri) || apiUri.Scheme is not ("https" or "http"))
        {
            throw Fail(context, $"'apiUrl' must be an http or https address, got '{apiUrl}'.");
        }

        var token = options.GetOptional("token", Token) ?? FromEnvironment("GITHUB_TOKEN") ?? FromEnvironment("GH_TOKEN")
            ?? throw Fail(context, "no token: give 'token' (a secret), or set GITHUB_TOKEN or GH_TOKEN.");

        if (notes is not null && notesFile is not null)
        {
            throw Fail(context, "give 'notes' or 'notesFile', not both.");
        }

        if (notesFile is not null)
        {
            var notesPath = Path.GetFullPath(Path.Combine(context.Workflow.WorkingDirectory, notesFile));
            notes = File.Exists(notesPath)
                ? await File.ReadAllTextAsync(notesPath, cancellationToken).ConfigureAwait(false)
                : throw Fail(context, $"notes file '{notesFile}' doesn't exist.");
        }

        var assets = ResolveAssets(context, options);

        using var client = new HttpClient(Handler ?? new SocketsHttpHandler(), disposeHandler: Handler is null) { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Loom", null));

        var releasesUrl = $"{apiUrl}/repos/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}/releases";
        var api = new Api(client, context, repository);

        var existing = await FindReleaseAsync(api, releasesUrl, tag, cancellationToken).ConfigureAwait(false);
        JsonElement release;
        if (existing is { } found)
        {
            if (!allowExisting)
            {
                throw Fail(context, $"a release for tag '{tag}' already exists: {found.GetProperty("html_url").GetString()}. Set 'allowExisting' to update it.");
            }

            var update = Json(writer =>
            {
                writer.WriteString("name", title);
                if (notes is not null)
                {
                    writer.WriteString("body", notes);
                }

                WriteOptional(writer, "draft", draft);
                WriteOptional(writer, "prerelease", prerelease);
            });
            release = (await api.SendAsync(HttpMethod.Patch, $"{releasesUrl}/{found.GetProperty("id").GetInt64()}", update, $"update the release for '{tag}'", cancellationToken).ConfigureAwait(false))!.Value;
            context.Workflow.Logger.LogInformation("Updated the existing release for {Tag}", tag);
        }
        else
        {
            var create = Json(writer =>
            {
                writer.WriteString("tag_name", tag);
                if (target is not null)
                {
                    writer.WriteString("target_commitish", target);
                }

                writer.WriteString("name", title);
                if (notes is not null)
                {
                    writer.WriteString("body", notes);
                }

                writer.WriteBoolean("draft", draft ?? false);
                writer.WriteBoolean("prerelease", prerelease ?? false);
                writer.WriteBoolean("generate_release_notes", generateNotes);
            });
            release = (await api.SendAsync(HttpMethod.Post, releasesUrl, create, $"create a release for '{tag}'", cancellationToken).ConfigureAwait(false))!.Value;
            context.Workflow.Logger.LogInformation("Created a release for {Tag}", tag);
        }

        await UploadAssetsAsync(api, context, releasesUrl, release, assets, cancellationToken).ConfigureAwait(false);

        var url = release.GetProperty("html_url").GetString() ?? "";
        if (captureUrlAs is not null)
        {
            context.Workflow.SetVariable(captureUrlAs, url);
        }

        context.Workflow.Logger.LogInformation("Release {Tag}: {Url}", tag, url);
    }

    /// <summary>The variable named by <c>captureUrlAs</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        var variable = CaptureUrlAs.IsSet ? CaptureUrlAs.Template : inputs.GetValueOrDefault("captureUrlAs");
        return string.IsNullOrWhiteSpace(variable) ? [] : [variable];
    }

    private string? FromEnvironment(string name) => GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;

    private List<string> ResolveAssets(StepContext context, TaskOptions options)
    {
        var patterns = options.GetList("files", Files);
        if (patterns.Count == 0)
        {
            return [];
        }

        var from = Path.GetFullPath(Path.Combine(context.Workflow.WorkingDirectory, options.Get("from", From, ".")));
        var assets = FileGlob.Match(from, patterns).Select(file => Path.Combine(from, file)).ToList();
        if (assets.Count == 0)
        {
            throw Fail(context, $"no files match 'files' in '{from}'.");
        }

        // An asset is named by its file name, so two files with the same name would collide.
        var duplicate = assets.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw Fail(context, $"more than one file is named '{duplicate.Key}', and an asset is named by its file name.");
        }

        return assets;
    }

    // Drafts have no tag until published, so GitHub's look-up by tag misses them; the list includes them.
    private static async Task<JsonElement?> FindReleaseAsync(Api api, string releasesUrl, string tag, CancellationToken cancellationToken)
    {
        var recent = await api.SendAsync(HttpMethod.Get, $"{releasesUrl}?per_page=100", null, "list the releases", cancellationToken).ConfigureAwait(false);
        if (recent is { ValueKind: JsonValueKind.Array } list)
        {
            foreach (var release in list.EnumerateArray())
            {
                if (release.TryGetProperty("tag_name", out var name) && name.GetString() == tag)
                {
                    return release;
                }
            }
        }

        // An older release, beyond the first page.
        return await api.SendAsync(HttpMethod.Get, $"{releasesUrl}/tags/{Uri.EscapeDataString(tag)}", null, $"look up the release for '{tag}'", cancellationToken, allowNotFound: true).ConfigureAwait(false);
    }

    private static async Task UploadAssetsAsync(Api api, StepContext context, string releasesUrl, JsonElement release, List<string> assets, CancellationToken cancellationToken)
    {
        if (assets.Count == 0)
        {
            return;
        }

        var uploadUrl = release.GetProperty("upload_url").GetString()!;
        var template = uploadUrl.IndexOf('{');
        if (template >= 0)
        {
            uploadUrl = uploadUrl[..template];
        }

        var existing = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (release.TryGetProperty("assets", out var current) && current.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in current.EnumerateArray())
            {
                existing[asset.GetProperty("name").GetString()!] = asset.GetProperty("id").GetInt64();
            }
        }

        foreach (var path in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (existing.TryGetValue(name, out var id))
            {
                await api.SendAsync(HttpMethod.Delete, $"{releasesUrl}/assets/{id}", null, $"replace the asset '{name}'", cancellationToken).ConfigureAwait(false);
            }

            var content = new StreamContent(File.OpenRead(path));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            await api.SendAsync(HttpMethod.Post, $"{uploadUrl}?name={Uri.EscapeDataString(name)}", content, $"upload '{name}'", cancellationToken).ConfigureAwait(false);
            context.Workflow.Logger.LogInformation("Uploaded {Asset} ({Size:N0} bytes)", name, new FileInfo(path).Length);
        }
    }

    private static ByteArrayContent Json(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return content;
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, bool? value)
    {
        if (value is { } flag)
        {
            writer.WriteBoolean(name, flag);
        }
    }

    private static LoomTaskException Fail(StepContext context, string message) => new($"Step '{context.DisplayName}': {message}");

    /// <summary>Sends a request and reads the JSON reply, turning an error reply into a step failure that quotes GitHub's message.</summary>
    private sealed class Api(HttpClient client, StepContext context, string repository)
    {
        public async Task<JsonElement?> SendAsync(HttpMethod method, string url, HttpContent? content, string what, CancellationToken cancellationToken, bool allowNotFound = false)
        {
            using var request = new HttpRequestMessage(method, url) { Content = content };
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw Fail(context, $"GitHub couldn't {what} in {repository}: {(int)response.StatusCode} {response.ReasonPhrase}{Detail(text)}{Hint(response.StatusCode)}");
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }

        // GitHub's own "message", and the codes in "errors" (e.g. already_exists), when the reply has them.
        private static string Detail(string text)
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                var detail = new StringBuilder();
                if (root.TryGetProperty("message", out var message) && message.GetString() is { Length: > 0 } words)
                {
                    detail.Append(": ").Append(words);
                }

                if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                {
                    var codes = errors.EnumerateArray()
                        .Select(error => error.ValueKind == JsonValueKind.Object
                            ? string.Join(' ', new[] { "field", "code", "message" }.Select(key => error.TryGetProperty(key, out var value) ? value.ToString() : null).Where(part => !string.IsNullOrEmpty(part)))
                            : error.ToString())
                        .Where(code => code.Length > 0)
                        .ToList();
                    if (codes.Count > 0)
                    {
                        detail.Append(" (").Append(string.Join("; ", codes)).Append(')');
                    }
                }

                return detail.ToString();
            }
            catch (JsonException)
            {
                return "";
            }
        }

        private static string Hint(HttpStatusCode status) => status switch
        {
            HttpStatusCode.Unauthorized => ". Check the token.",
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound =>
                ". Check the repository name, and that the token can write its contents (in GitHub Actions: permissions: contents: write).",
            _ => ".",
        };
    }
}
