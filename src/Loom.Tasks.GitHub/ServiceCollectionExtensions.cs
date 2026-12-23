using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks.GitHub;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers Loom's GitHub tasks: github-release.</summary>
    public static IServiceCollection AddGitHubTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, GitHubReleaseTask>();
}
