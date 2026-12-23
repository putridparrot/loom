namespace Loom.Core.Tests;

/// <summary>The gate behind <c>.Exclusive(...)</c>: one holder, waiters served in order, the holder always known.</summary>
public sealed class ExclusiveGateTests
{
    private static readonly Action<string> Ignore = _ => { };

    [Fact]
    public async Task AFreeGate_IsTakenAtOnce_WithoutWaiting()
    {
        var gate = new ExclusiveGate();
        var waitedFor = new List<string>();

        await gate.EnterAsync("a", waitedFor.Add, CancellationToken.None);

        Assert.Empty(waitedFor);
    }

    [Fact]
    public async Task AWaiter_IsToldWhoHasIt_AndGetsItWhenTheHolderLeaves()
    {
        var gate = new ExclusiveGate();
        await gate.EnterAsync("a", Ignore, CancellationToken.None);

        var waitedFor = new List<string>();
        var b = gate.EnterAsync("b", waitedFor.Add, CancellationToken.None);

        Assert.Equal(["a"], waitedFor);
        Assert.False(b.IsCompleted);

        gate.Exit();
        await b.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Waiters_AreServedInTheOrderTheyAsked_AndEachIsToldTheCurrentHolder()
    {
        var gate = new ExclusiveGate();
        await gate.EnterAsync("a", Ignore, CancellationToken.None);
        var b = gate.EnterAsync("b", Ignore, CancellationToken.None);
        var c = gate.EnterAsync("c", Ignore, CancellationToken.None);

        gate.Exit();
        await b.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(c.IsCompleted);

        // b holds it now, so a newcomer is told 'b', never left without a name.
        var waitedFor = new List<string>();
        var d = gate.EnterAsync("d", waitedFor.Add, CancellationToken.None);
        Assert.Equal(["b"], waitedFor);

        gate.Exit();
        await c.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(d.IsCompleted);

        gate.Exit();
        await d.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ACancelledWaiter_LeavesTheQueue_AndTheNextOneGetsIt()
    {
        var gate = new ExclusiveGate();
        await gate.EnterAsync("a", Ignore, CancellationToken.None);
        using var cancel = new CancellationTokenSource();
        var b = gate.EnterAsync("b", Ignore, cancel.Token);
        var c = gate.EnterAsync("c", Ignore, CancellationToken.None);

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);

        gate.Exit();
        await c.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task AfterTheLastHolderLeaves_TheGateIsFreeAgain()
    {
        var gate = new ExclusiveGate();
        await gate.EnterAsync("a", Ignore, CancellationToken.None);
        gate.Exit();

        var waitedFor = new List<string>();
        await gate.EnterAsync("b", waitedFor.Add, CancellationToken.None);

        Assert.Empty(waitedFor);
    }
}
