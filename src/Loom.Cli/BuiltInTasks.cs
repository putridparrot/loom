using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.Azure;
using Loom.Tasks.DotNet;
using Loom.Tasks.Git;
using Loom.Tasks.GitHub;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Cli;

internal static class BuiltInTasks
{
    /// <summary>A service collection with every built-in task registered, to add plugin tasks to.</summary>
    public static IServiceCollection NewServiceCollection() => new ServiceCollection()
        .AddLoomBuiltInTasks()
        .AddDotNetTasks()
        .AddGitTasks()
        .AddGitHubTasks()
        .AddAzureTasks();

    public static IReadOnlyList<ITask> All() => NewServiceCollection().BuildServiceProvider().GetServices<ITask>().ToList();
}
