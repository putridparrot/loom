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
    public void Constructor_ThrowsWhenTwoTasksShareAName()
    {
        var first = new RecordingTask("dupe");
        var second = new RecordingTask("dupe");

        Assert.Throws<LoomException>(() => new TaskRegistry([first, second]));
    }
}
