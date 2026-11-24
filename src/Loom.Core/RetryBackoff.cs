namespace Loom.Core;

/// <summary>How long to wait before retrying a failed step; shared by <see cref="Workflow"/> and <see cref="WorkflowRunner"/>.</summary>
internal static class RetryBackoff
{
    /// <summary>Doubling stops here, unless the configured delay is itself longer.</summary>
    internal static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    internal static readonly TimeSpan MaxDelay = TimeSpan.FromDays(1);

    internal static bool IsValid(TimeSpan delay) => delay >= TimeSpan.Zero && delay <= MaxDelay;

    /// <param name="retryDelay">The configured delay before the first retry.</param>
    /// <param name="failedAttempt">The 1-based attempt that just failed.</param>
    internal static TimeSpan DelayAfter(TimeSpan? retryDelay, int failedAttempt)
    {
        if (retryDelay is not { } delay || delay <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        for (var i = 1; i < failedAttempt && delay < MaxBackoff; i++)
        {
            delay *= 2;
            if (delay > MaxBackoff)
            {
                delay = MaxBackoff;
            }
        }

        return delay;
    }

    /// <summary>The end of the "failed" log message, e.g. "retrying in 00:00:05".</summary>
    internal static string Describe(TimeSpan delay) => delay > TimeSpan.Zero ? $"retrying in {delay}" : "retrying";

    /// <summary>The dry-run suffix for a step's retries; empty when it has none.</summary>
    internal static string DescribePlan(int retries, TimeSpan? retryDelay)
    {
        if (retries <= 0)
        {
            return "";
        }

        return retryDelay is { } delay && delay > TimeSpan.Zero
            ? $" (up to {retries} retries, first after {delay})"
            : $" (up to {retries} retries)";
    }
}
