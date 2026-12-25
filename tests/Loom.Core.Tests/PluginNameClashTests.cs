using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

/// <summary>Tasks with the same name, from real plugin assemblies: refused, but only for a workflow that uses the name.</summary>
public sealed class PluginNameClashTests : IDisposable
{
    private readonly string _plugins = Directory.CreateTempSubdirectory("loom-plugin-clash-").FullName;

    public void Dispose()
    {
        // A loaded plugin stays locked while the tests run, so some files may be left behind.
        try
        {
            Directory.Delete(_plugins, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void APluginAgainstAnotherTask_NamesBothClassesAndThePluginsFile()
    {
        var file = AddPlugin("Acme", "deploy");
        var registry = new TaskRegistry([new RecordingTask("deploy"), .. Load()]);

        var ex = Assert.Throws<LoomException>(() => registry.Resolve("deploy"));

        Assert.Equal(
            $"More than one task is called 'deploy': Loom.Core.Tests.RecordingTask (Loom.Core.Tests) and Acme.PluginTask ({file}). " +
            "Rename the plugin's task, with a prefix of your own such as 'my-deploy'.",
            ex.Message);
        Assert.Equal([ex.Message], registry.Clashes);
    }

    [Fact]
    public void TwoPlugins_NamesBothFiles()
    {
        var first = AddPlugin("Acme", "deploy");
        var second = AddPlugin("Contoso", "deploy");

        var ex = Assert.Throws<LoomException>(() => new TaskRegistry(Load()).Resolve("deploy"));

        Assert.Contains($"Acme.PluginTask ({first})", ex.Message);
        Assert.Contains($"Contoso.PluginTask ({second})", ex.Message);
        Assert.Contains("Rename one of them", ex.Message);
    }

    [Theory]
    [InlineData("deploy")]
    [InlineData("Deploy")]
    [InlineData("DEPLOY")]
    public void NamesThatDifferOnlyInCase_Clash_HoweverTheStepWritesIt(string used)
    {
        AddPlugin("Acme", "Deploy");
        var registry = new TaskRegistry([new RecordingTask("deploy"), .. Load()]);

        Assert.Contains("called 'deploy', ignoring case:", Assert.Throws<LoomException>(() => registry.Resolve(used)).Message);
    }

    [Fact]
    public async Task OnlyAWorkflowThatUsesTheName_Fails()
    {
        AddPlugin("Acme", "deploy");
        var other = new RecordingTask("other");
        var registry = new TaskRegistry([new RecordingTask("deploy"), other, .. Load()]);

        Assert.Equal(0, await Workflow.FromProject(Project("other"), registry).RunAsync([]));
        Assert.Single(other.Invocations);
        Assert.Equal(["other"], registry.AvailableTaskNames);
        Assert.Contains("More than one task is called 'deploy'", Assert.Throws<LoomException>(() => Workflow.FromProject(Project("deploy"), registry)).Message);
    }

    private static LoomProject Project(string task) => new() { Name = "test", Steps = [new TaskStep { Task = task }] };

    private List<ITask> Load() => PluginLoader.LoadFrom(_plugins, NullLogger.Instance);

    private string AddPlugin(string name, string taskName) => PluginFixtureCompiler.CompileToDirectory(
        $$"""
        using System.Threading;
        using System.Threading.Tasks;
        using Loom.Core;

        namespace {{name}};

        public sealed class PluginTask : ITask
        {
            public string Name => "{{taskName}}";
            public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
        }
        """,
        name,
        Path.Combine(_plugins, name));
}
