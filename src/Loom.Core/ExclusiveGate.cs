namespace Loom.Core;

/// <summary>
/// One shared resource that targets name with <c>.Exclusive(...)</c>: one target holds it at a time,
/// and the others wait their turn in the order they asked. The holder changes under the same lock as
/// the hand-over, so a waiting target always learns who has the resource.
/// </summary>
internal sealed class ExclusiveGate
{
    private readonly object _sync = new();
    private readonly LinkedList<(string Target, TaskCompletionSource Granted)> _waiting = new();
    private string? _holder;

    /// <summary>
    /// Takes the resource for <paramref name="target"/>, waiting if another target has it;
    /// <paramref name="onWait"/> is told that target's name first.
    /// </summary>
    public async Task EnterAsync(string target, Action<string> onWait, CancellationToken cancellationToken)
    {
        LinkedListNode<(string Target, TaskCompletionSource Granted)> node;
        string holder;
        lock (_sync)
        {
            if (_holder is null)
            {
                _holder = target;
                return;
            }

            holder = _holder;
            node = _waiting.AddLast((target, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
        }

        onWait(holder);

        try
        {
            await node.Value.Granted.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                if (node.List is not null)
                {
                    // Still waiting: leave the queue.
                    _waiting.Remove(node);
                    throw;
                }
            }

            // It was handed over just as the wait was cancelled: pass it on.
            Exit();
            throw;
        }
    }

    /// <summary>Gives the resource up, to the target that has waited longest, if any.</summary>
    public void Exit()
    {
        lock (_sync)
        {
            if (_waiting.First is { } next)
            {
                _waiting.RemoveFirst();
                _holder = next.Value.Target;
                next.Value.Granted.SetResult();
            }
            else
            {
                _holder = null;
            }
        }
    }
}
