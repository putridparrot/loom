using Loom.Testing;

namespace Loom.Tasks.Tests;

/// <summary>A value given with <c>--set</c> isn't replaced by a task that would set the same variable.</summary>
public sealed class SetValueWinsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-set-wins-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Exec_KeepsIt()
    {
        var harness = new TaskHarness().WithOverride("out", "given");
        harness.Processes.RespondToProgram("tool", output: "captured");

        await harness.RunAsync(new ExecTask { Command = "tool", CaptureStdoutAs = "out", CaptureExitCodeAs = "code" });

        Assert.Equal("given", harness.Variables["out"]);
        Assert.Equal("0", harness.Variables["code"]);
    }

    [Fact]
    public async Task JsonPeekAndXmlPeek_KeepIt()
    {
        File.WriteAllText(Path.Combine(_root, "a.json"), """{ "version": "1.2.3" }""");
        File.WriteAllText(Path.Combine(_root, "a.xml"), "<v>1.2.3</v>");
        var harness = new TaskHarness().InDirectory(_root).WithOverride("json", "given").WithOverride("xml", "given");

        await harness.RunAsync(new JsonPeekTask { File = "a.json", Path = "version", Variable = "json" });
        await harness.RunAsync(new XmlPeekTask { File = "a.xml", XPath = "/v", Variable = "xml" });

        Assert.Equal("given", harness.Variables["json"]);
        Assert.Equal("given", harness.Variables["xml"]);
    }
}
