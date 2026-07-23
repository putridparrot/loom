using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

public class PluginLoaderTests : IDisposable
{
    private readonly string _pluginDirectory = Directory.CreateTempSubdirectory("loom-plugin-tests-").FullName;

    public void Dispose()
    {
        // A loaded plugin assembly stays locked on disk by the OS for as long as this test
        // process is running (this is real behavior, not a test artifact - it applies to any
        // "loom-plugins" folder while a `loom run` process has it loaded too), so the temp
        // directory can't always be fully cleaned up immediately. Leftover files are harmless.
        try
        {
            Directory.Delete(_pluginDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void LoadFrom_ReturnsEmptyWhenDirectoryDoesNotExist()
    {
        var tasks = PluginLoader.LoadFrom(Path.Combine(_pluginDirectory, "does-not-exist"), NullLogger.Instance);

        Assert.Empty(tasks);
    }

    [Fact]
    public void LoadFrom_ReturnsEmptyForAnEmptyDirectory()
    {
        var tasks = PluginLoader.LoadFrom(_pluginDirectory, NullLogger.Instance);

        Assert.Empty(tasks);
    }

    [Fact]
    public void LoadFrom_SkipsAnInvalidDllWithoutThrowing()
    {
        File.WriteAllBytes(Path.Combine(_pluginDirectory, "not-a-real-assembly.dll"), [1, 2, 3, 4]);

        var tasks = PluginLoader.LoadFrom(_pluginDirectory, NullLogger.Instance);

        Assert.Empty(tasks);
    }

    [Fact]
    public async Task LoadFrom_DiscoversAndInstantiatesARealCompiledTask()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using Loom.Core;

            namespace PluginFixture;

            public sealed class GreetingTask : ITask
            {
                public string Name => "greet";

                public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
                {
                    var name = context.GetInput("name", "world");
                    context.Workflow.Variables["greeted"] = name;
                    return Task.CompletedTask;
                }
            }
            """;

        PluginFixtureCompiler.CompileToDirectory(source, "GreetingPlugin", _pluginDirectory);

        var tasks = PluginLoader.LoadFrom(_pluginDirectory, NullLogger.Instance);

        var task = Assert.Single(tasks);
        Assert.Equal("greet", task.Name);

        var context = new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = _pluginDirectory, Logger = NullLogger.Instance },
            DisplayName = "greet",
            Inputs = new Dictionary<string, string> { ["name"] = "Loom" },
        };

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("Loom", context.Workflow.Variables["greeted"]);
    }

    [Fact]
    public void LoadFrom_IgnoresTypesWithoutAParameterlessConstructor()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using Loom.Core;

            namespace PluginFixture;

            public sealed class NoParameterlessConstructorTask : ITask
            {
                public NoParameterlessConstructorTask(string requiredArgument) { }

                public string Name => "no-ctor";

                public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
            }
            """;

        PluginFixtureCompiler.CompileToDirectory(source, "NoCtorPlugin", _pluginDirectory);

        var tasks = PluginLoader.LoadFrom(_pluginDirectory, NullLogger.Instance);

        Assert.Empty(tasks);
    }

    [Fact]
    public void LoadFrom_TwoPluginsWithDifferentTasksBothLoad()
    {
        const string firstSource = """
            using System.Threading;
            using System.Threading.Tasks;
            using Loom.Core;

            namespace PluginFixtureA;

            public sealed class FirstTask : ITask
            {
                public string Name => "first";
                public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
            }
            """;
        const string secondSource = """
            using System.Threading;
            using System.Threading.Tasks;
            using Loom.Core;

            namespace PluginFixtureB;

            public sealed class SecondTask : ITask
            {
                public string Name => "second";
                public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
            }
            """;

        PluginFixtureCompiler.CompileToDirectory(firstSource, "PluginA", _pluginDirectory);
        PluginFixtureCompiler.CompileToDirectory(secondSource, "PluginB", _pluginDirectory);

        var tasks = PluginLoader.LoadFrom(_pluginDirectory, NullLogger.Instance);

        Assert.Equal(["first", "second"], tasks.Select(t => t.Name).Order());
    }

    [Fact]
    public void LoadFrom_DiscoversAPluginPlacedInItsOwnSubdirectory()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using Loom.Core;

            namespace PluginFixture;

            public sealed class SubdirectoryTask : ITask
            {
                public string Name => "from-subdirectory";
                public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
            }
            """;

        // The recommended layout for a plugin with its own dependencies - dotnet publish -o
        // loom-plugins/MyPlugin naturally produces exactly this shape.
        var subdirectory = Path.Combine(_pluginDirectory, "MyPlugin");
        PluginFixtureCompiler.CompileToDirectory(source, "SubdirectoryPlugin", subdirectory);

        var tasks = PluginLoader.LoadFrom(_pluginDirectory, NullLogger.Instance);

        var task = Assert.Single(tasks);
        Assert.Equal("from-subdirectory", task.Name);
    }

    [Fact]
    public void LoadFrom_DoesNotRecurseMoreThanOneLevelDeep()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using Loom.Core;

            namespace PluginFixture;

            public sealed class TooDeepTask : ITask
            {
                public string Name => "too-deep";
                public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
            }
            """;

        var tooDeep = Path.Combine(_pluginDirectory, "MyPlugin", "nested");
        PluginFixtureCompiler.CompileToDirectory(source, "TooDeepPlugin", tooDeep);

        var tasks = PluginLoader.LoadFrom(_pluginDirectory, NullLogger.Instance);

        Assert.Empty(tasks);
    }
}
