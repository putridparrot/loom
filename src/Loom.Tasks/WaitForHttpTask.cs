using System.Diagnostics;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Requests a URL until it answers as expected, or fails when <see cref="TimeoutSeconds"/> runs
/// out: a health check after a deploy, or a wait for a container started in an earlier step.
/// Connection errors and unexpected answers are retried alike.
/// </summary>
[TaskDescription("Requests a URL until it answers as expected, or fails when the timeout runs out: a health check after a deploy, or a wait for a container to start.")]
public sealed class WaitForHttpTask : ITask
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(1) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public string Name => "wait-for-http";

    /// <summary>The URL to request with GET. Required.</summary>
    [TaskInput(Required = true, Description = "The URL to request with GET.")]
    public InputString Url { get; init; }

    /// <summary>Status codes that count as healthy. Defaults to any 2xx.</summary>
    [TaskInput(Description = "Status codes that count as healthy. Defaults to any 2xx.")]
    public IReadOnlyList<int>? ExpectedStatus { get; init; }

    /// <summary>Text the response body must contain, e.g. <c>Healthy</c>. Optional.</summary>
    [TaskInput(Description = "Text the response body must contain, e.g. Healthy.")]
    public InputString Contains { get; init; }

    /// <summary>How long to keep trying. Defaults to 60 seconds.</summary>
    [TaskInput(Description = "How long to keep trying, in seconds. Defaults to 60.")]
    public int? TimeoutSeconds { get; init; }

    /// <summary>The pause between attempts. Defaults to 2 seconds.</summary>
    [TaskInput(Description = "The pause between attempts, in seconds. Defaults to 2.")]
    public int? IntervalSeconds { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "url", "expectedStatus", "contains", "timeoutSeconds", "intervalSeconds");
        var url = options.GetRequired("url", Url);
        var expected = options.GetIntList("expectedStatus", ExpectedStatus);
        var contains = options.GetOptional("contains", Contains);
        var timeout = TimeSpan.FromSeconds(Positive(options.GetInt("timeoutSeconds", TimeoutSeconds) ?? 60, "timeoutSeconds", context));
        var interval = TimeSpan.FromSeconds(Positive(options.GetInt("intervalSeconds", IntervalSeconds) ?? 2, "intervalSeconds", context));

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{url}' isn't an http or https URL.");
        }

        var logger = context.Workflow.Logger;
        var clock = Stopwatch.StartNew();
        var attempt = 0;
        string lastProblem;

        while (true)
        {
            attempt++;

            // One slow request can't use up the whole wait.
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var remaining = timeout - clock.Elapsed;
            requestTimeout.CancelAfter(remaining < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : Min(TimeSpan.FromSeconds(30), remaining));

            try
            {
                using var response = await Client.GetAsync(uri, requestTimeout.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                var statusOk = expected.Count == 0 ? status is >= 200 and < 300 : expected.Contains(status);

                if (statusOk && contains is not null)
                {
                    var body = await response.Content.ReadAsStringAsync(requestTimeout.Token).ConfigureAwait(false);
                    lastProblem = body.Contains(contains, StringComparison.Ordinal) ? "" : $"status {status}, but the body doesn't contain '{contains}'";
                }
                else
                {
                    lastProblem = statusOk ? "" : $"status {status}";
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastProblem = "no answer in time";
            }
            catch (HttpRequestException ex)
            {
                lastProblem = ex.Message;
            }

            if (lastProblem.Length == 0)
            {
                logger.LogInformation("'{Url}' is ready (attempt {Attempt}, after {Seconds:0.0}s)", url, attempt, clock.Elapsed.TotalSeconds);
                return;
            }

            logger.LogDebug("'{Url}' isn't ready (attempt {Attempt}): {Problem}", url, attempt, lastProblem);

            if (clock.Elapsed + interval >= timeout)
            {
                throw new LoomTaskException(
                    $"Step '{context.DisplayName}': '{url}' wasn't ready after {timeout.TotalSeconds:0}s ({attempt} attempt(s)); last: {lastProblem}.");
            }

            await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static int Positive(int value, string name, StepContext context) =>
        value >= 1 ? value : throw new LoomTaskException($"Step '{context.DisplayName}': '{name}' must be at least 1, got {value}.");
}
