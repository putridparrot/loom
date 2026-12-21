using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class RenderTemplateTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-render-template-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task ExecuteAsync_SubstitutesAVariable()
    {
        WriteTemplate("Hello {{ name }}!");

        await RunAsync(variables: new Dictionary<string, string> { ["name"] = "Loom" });

        Assert.Equal("Hello Loom!", ReadOutput());
    }

    [Fact]
    public async Task ExecuteAsync_SupportsConditionals()
    {
        WriteTemplate("{{ if environment == \"production\" }}debug=false{{ else }}debug=true{{ end }}");

        await RunAsync(variables: new Dictionary<string, string> { ["environment"] = "production" });

        Assert.Equal("debug=false", ReadOutput());
    }

    [Fact]
    public async Task ExecuteAsync_SupportsLoopsOverASplitVariable()
    {
        WriteTemplate("{{ for host in allowed_hosts | string.split ',' }}[{{ host }}]{{ end }}");

        await RunAsync(variables: new Dictionary<string, string> { ["allowed_hosts"] = "a.example.com,b.example.com" });

        Assert.Equal("[a.example.com][b.example.com]", ReadOutput());
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenTemplateFileIsMissing()
    {
        var task = new RenderTemplateTask();
        var context = NewStepContext();

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsOnAMalformedTemplate()
    {
        WriteTemplate("{{ if environment }}unterminated");

        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync());
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenRenderingFails()
    {
        WriteTemplate("{{ this_function_does_not_exist() }}");

        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync());
    }

    [Theory]
    [InlineData("value={{ missing }}")]
    [InlineData("{{ if missing }}x{{ end }}")]
    public async Task ExecuteAsync_ThrowsOnAnUndefinedVariableWithoutWritingOutput(string template)
    {
        WriteTemplate(template);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync());

        Assert.Contains("missing", ex.Message);
        Assert.False(File.Exists(Path.Combine(_root, "output.txt")));
    }

    [Fact]
    public async Task ExecuteAsync_RendersAnUndefinedVariableAsEmptyWhenAllowed()
    {
        WriteTemplate("value={{ missing }}");

        await RunAsync(allowUndefined: "true");

        Assert.Equal("value=", ReadOutput());
    }

    [Fact]
    public async Task ExecuteAsync_AllowsVariablesTheTemplateDefinesItself()
    {
        WriteTemplate("{{ x = 'a' }}{{ for i in 1..2 }}{{ x }}{{ i }}{{ for.last }} {{ end }}");

        await RunAsync();

        Assert.Equal("a1false a2true ", ReadOutput());
    }

    [Fact]
    public async Task ExecuteAsync_TakesItsOptionsAsProperties()
    {
        WriteTemplate("value={{ missing }}");
        var context = NewStepContext();
        var task = new RenderTemplateTask { Template = "template.scriban", Output = "other.txt", AllowUndefined = true };

        await task.ExecuteAsync(new StepContext { Workflow = context.Workflow, DisplayName = "render", Inputs = new Dictionary<string, string>() }, CancellationToken.None);

        Assert.Equal("value=", File.ReadAllText(Path.Combine(_root, "other.txt")));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsForAnUnknownInput()
    {
        WriteTemplate("x");
        var context = NewStepContext();
        var inputs = new Dictionary<string, string>(context.Inputs) { ["allowUndefind"] = "true" };

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new RenderTemplateTask().ExecuteAsync(new StepContext { Workflow = context.Workflow, DisplayName = "render", Inputs = inputs }, CancellationToken.None));

        Assert.Contains("allowUndefind", ex.Message);
    }

    private void WriteTemplate(string contents) => File.WriteAllText(Path.Combine(_root, "template.scriban"), contents);

    private string ReadOutput() => File.ReadAllText(Path.Combine(_root, "output.txt"));

    private async Task RunAsync(IReadOnlyDictionary<string, string>? variables = null, string allowUndefined = "")
    {
        var task = new RenderTemplateTask();
        var context = NewStepContext(variables, allowUndefined);
        await task.ExecuteAsync(context, CancellationToken.None);
    }

    private StepContext NewStepContext(IReadOnlyDictionary<string, string>? variables = null, string allowUndefined = "") => new()
    {
        Workflow = new WorkflowContext
        {
            WorkingDirectory = _root,
            Logger = NullLogger.Instance,
            Variables = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(variables ?? new Dictionary<string, string>()),
        },
        DisplayName = "render",
        Inputs = new Dictionary<string, string>
        {
            ["template"] = "template.scriban",
            ["output"] = "output.txt",
            ["allowUndefined"] = allowUndefined,
        },
    };
}
