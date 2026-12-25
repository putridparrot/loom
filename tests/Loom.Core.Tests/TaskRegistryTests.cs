namespace Loom.Core.Tests;

public class TaskRegistryTests
{
    [Fact]
    public void Resolve_ReturnsRegisteredTask()
    {
        var task = new RecordingTask("noop");
        var registry = new TaskRegistry([task]);

        Assert.Same(task, registry.Resolve("noop"));
    }

    [Fact]
    public void Resolve_IsCaseInsensitive()
    {
        var task = new RecordingTask("Noop");
        var registry = new TaskRegistry([task]);

        Assert.Same(task, registry.Resolve("noop"));
    }

    [Fact]
    public void Resolve_ThrowsForUnknownTask()
    {
        var registry = new TaskRegistry([]);

        var ex = Assert.Throws<LoomException>(() => registry.Resolve("does-not-exist"));

        Assert.Contains("does-not-exist", ex.Message);
    }

    [Fact]
    public void Resolve_ThrowsWhenTwoTasksShareTheName_ButNotForOthers()
    {
        var first = new RecordingTask("dupe");
        var second = new RecordingTask("dupe");

        var other = new RecordingTask("other");
        var registry = new TaskRegistry([first, other, second]);

        Assert.Same(other, registry.Resolve("other"));
        Assert.Contains("More than one task is called 'dupe'", Assert.Throws<LoomException>(() => registry.Resolve("dupe")).Message);
    }
}
