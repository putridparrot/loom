using System.Globalization;
using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Sends one HTTP request and checks the status it gets back: a Slack or Teams webhook, a
/// deployment API, a cache purge. The response's body and status can be captured into variables.
/// Without <see cref="Method"/>, a request with a body is a POST and one without is a GET.
/// </summary>
[TaskDescription("Sends an HTTP request, such as a Slack or Teams webhook or a call to a deployment API, and fails unless the status is the one expected. The response's body and status can be captured into variables.")]
public sealed class HttpRequestTask : ITask, ISetsVariables
{
    private const int SnippetLength = 500;

    private static readonly HttpClient Client = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(1) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public string Name => "http-request";

    /// <summary>The http or https URL. Required. A webhook URL is a credential: give it from a secret.</summary>
    [TaskInput(Required = true, Description = "The http or https URL. A webhook URL is a credential, so give it from a secret, e.g. $(slack_webhook).")]
    public InputString Url { get; init; }

    /// <summary>The method, e.g. <c>PUT</c>. Defaults to <c>POST</c> with a body and <c>GET</c> without.</summary>
    [TaskInput(Description = "The method, e.g. PUT or DELETE. Defaults to POST when there's a body, else GET.")]
    public InputString Method { get; init; }

    /// <summary>Request headers as <c>Name: value</c> items, e.g. <c>Authorization: Bearer $(token)</c>.</summary>
    [TaskInput(Description = "Request headers as Name: value items, e.g. Authorization: Bearer $(token).")]
    public IReadOnlyList<InputString>? Headers { get; init; }

    /// <summary>The request body, e.g. a JSON message. Not with <see cref="BodyFile"/>.</summary>
    [TaskInput(Description = "The request body, e.g. a JSON message such as {\"text\": \"Released $(release_version)\"}. Not with bodyFile.")]
    public InputString Body { get; init; }

    /// <summary>A file to send as the body, as it is, relative to the working directory. Not with <see cref="Body"/>.</summary>
    [TaskInput(Description = "A file to send as the body, unchanged, relative to the working directory. Not with body.")]
    public InputString BodyFile { get; init; }

    /// <summary>The body's content type. Defaults to <c>application/json</c>.</summary>
    [TaskInput(Description = "The body's content type. Defaults to application/json.")]
    public InputString ContentType { get; init; }

    /// <summary>Status codes that count as success. Defaults to any 2xx.</summary>
    [TaskInput(Description = "Status codes that count as success. Defaults to any 2xx.")]
    public IReadOnlyList<int>? ExpectedStatus { get; init; }

    /// <summary>A variable to store the response body in. If it's a secret, the body isn't logged or quoted in errors.</summary>
    [TaskInput(Description = "A variable to store the response body in. If it is a secret, the body isn't logged or quoted in an error.")]
    public InputString CaptureBodyAs { get; init; }

    /// <summary>A variable to store the status code in, e.g. <c>201</c>.</summary>
    [TaskInput(Description = "A variable to store the status code in, e.g. 201.")]
    public InputString CaptureStatusAs { get; init; }

    /// <summary>How long the request may take, in seconds. Defaults to 100.</summary>
    [TaskInput(Description = "How long the request may take, in seconds. Defaults to 100.")]
    public int? TimeoutSeconds { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(
            context, "url", "method", "headers", "body", "bodyFile", "contentType", "expectedStatus", "captureBodyAs", "captureStatusAs", "timeoutSeconds");
        var url = options.GetRequired("url", Url);
        var body = options.GetOptional("body", Body);
        var bodyFile = options.GetOptional("bodyFile", BodyFile);
        var contentType = options.Get("contentType", ContentType, "application/json");
        var expected = options.GetIntList("expectedStatus", ExpectedStatus);
        var captureBodyAs = options.GetOptional("captureBodyAs", CaptureBodyAs);
        var captureStatusAs = options.GetOptional("captureStatusAs", CaptureStatusAs);
        var timeoutSeconds = options.GetInt("timeoutSeconds", TimeoutSeconds) ?? 100;
        var headers = options.GetList("headers", Headers);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw Fail(context, "'url' must be an http or https address.");
        }

        if (body is not null && bodyFile is not null)
        {
            throw Fail(context, "give 'body' or 'bodyFile', not both.");
        }

        if (timeoutSeconds < 1)
        {
            throw Fail(context, $"'timeoutSeconds' must be at least 1, got {timeoutSeconds}.");
        }

        byte[]? content = null;
        if (body is not null)
        {
            content = Encoding.UTF8.GetBytes(body);
        }
        else if (bodyFile is not null)
        {
            var path = FilePaths.Resolve(context, bodyFile);
            content = File.Exists(path)
                ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)
                : throw Fail(context, $"body file '{bodyFile}' doesn't exist.");
        }

        var methodName = (options.GetOptional("method", Method) ?? (content is null ? "GET" : "POST")).Trim().ToUpperInvariant();
        HttpMethod method;
        try
        {
            method = new HttpMethod(methodName);
        }
        catch (FormatException)
        {
            throw Fail(context, $"'method' isn't a valid HTTP method: '{methodName}'.");
        }

        using var request = new HttpRequestMessage(method, uri);
        if (content is not null)
        {
            request.Content = new ByteArrayContent(content);
            if (!request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType))
            {
                throw Fail(context, $"'contentType' isn't a valid content type: '{contentType}'.");
            }
        }

        foreach (var header in headers)
        {
            AddHeader(context, request, header);
        }

        // The URL may be a credential (a webhook); the log redacts it when it's a secret's value.
        context.Workflow.Logger.LogInformation("{Method} {Url}", methodName, url);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        int status;
        string reason;
        string responseBody;
        try
        {
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            reason = response.ReasonPhrase ?? "";
            responseBody = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Fail(context, $"{methodName} {url} took longer than {timeoutSeconds}s.");
        }
        catch (HttpRequestException ex)
        {
            throw Fail(context, $"{methodName} {url} failed: {ex.Message}");
        }

        // Captured even when the status is wrong, for a later step (with continueOnError) to look at.
        if (captureBodyAs is not null)
        {
            context.Workflow.SetVariable(captureBodyAs, responseBody);
        }

        if (captureStatusAs is not null)
        {
            context.Workflow.SetVariable(captureStatusAs, status.ToString(CultureInfo.InvariantCulture));
        }

        var bodyIsSecret = captureBodyAs is not null && context.Workflow.IsSecret(captureBodyAs);
        var success = expected.Count == 0 ? status is >= 200 and <= 299 : expected.Contains(status);
        if (!success)
        {
            var wanted = expected.Count == 0 ? "a 2xx status" : string.Join(" or ", expected);
            var quoted = bodyIsSecret || responseBody.Length == 0 ? "" : $": {Snippet(responseBody)}";
            throw Fail(context, $"{methodName} {url} answered {status} {reason}, not {wanted}{quoted}");
        }

        context.Workflow.Logger.LogInformation("{Status} {Reason}", status, reason);
        if (!bodyIsSecret && responseBody.Length > 0)
        {
            context.Workflow.Logger.LogDebug("Response: {Body}", Snippet(responseBody));
        }
    }

    /// <summary>The variables named by <c>captureBodyAs</c> and <c>captureStatusAs</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        foreach (var (property, name) in new[] { (CaptureBodyAs, "captureBodyAs"), (CaptureStatusAs, "captureStatusAs") })
        {
            var variable = property.IsSet ? property.Template : inputs.GetValueOrDefault(name);
            if (!string.IsNullOrWhiteSpace(variable))
            {
                yield return variable;
            }
        }
    }

    // A header's value is often a credential, so an error names the header but never quotes it.
    private static void AddHeader(StepContext context, HttpRequestMessage request, string header)
    {
        var separator = header.IndexOf(':');
        var name = separator > 0 ? header[..separator].Trim() : "";
        var value = separator > 0 ? header[(separator + 1)..].Trim() : "";
        if (name.Length == 0)
        {
            throw Fail(context, "'headers' expects 'Name: value' items; one isn't.");
        }

        if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
        {
            throw Fail(context, "set the body's content type with 'contentType', not in 'headers'.");
        }

        if (request.Headers.TryAddWithoutValidation(name, value)
            || (request.Content is not null && request.Content.Headers.TryAddWithoutValidation(name, value)))
        {
            return;
        }

        throw Fail(context, request.Content is null
            ? $"the header '{name}' isn't valid here; a content header needs a body."
            : $"the header '{name}' isn't valid.");
    }

    private static string Snippet(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= SnippetLength ? line : line[..SnippetLength] + "...";
    }

    private static LoomTaskException Fail(StepContext context, string message) => new($"Step '{context.DisplayName}': {message}");
}
