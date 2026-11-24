using Loom.Core;

namespace Loom.Cli;

/// <summary>Runs something that Ctrl+C can stop, turning a cancelled run into an exit code rather than an error.</summary>
internal static class CancellableRun
{
    /// <summary>The conventional exit code for a process stopped by Ctrl+C (128 + SIGINT).</summary>
    internal const int CancelledExitCode = 130;

    internal static async Task<int> RunAsync(Func<CancellationToken, Task> run, CancellationToken cancellationToken = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // A first Ctrl+C asks the run to stop; a second falls through to the default handler,
        // which terminates the process even if a step is ignoring its cancellation token.
        ConsoleCancelEventHandler onCancelKeyPress = (_, e) =>
        {
            if (!cancellation.IsCancellationRequested)
            {
                e.Cancel = true;
                cancellation.Cancel();
            }
        };

        Console.CancelKeyPress += onCancelKeyPress;
        try
        {
            await run(cancellation.Token);
            return 0;
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && ex is (OperationCanceledException or LoomException))
        {
            // Ctrl+C reaches child processes too, so a step may report its child's exit code
            // before noticing the cancellation itself.
            if (ex is LoomException)
            {
                Console.Error.WriteLine($"loom: {ex.Message}");
            }

            Console.Error.WriteLine("loom: Workflow was cancelled before it completed.");
            return CancelledExitCode;
        }
        finally
        {
            Console.CancelKeyPress -= onCancelKeyPress;
        }
    }
}
