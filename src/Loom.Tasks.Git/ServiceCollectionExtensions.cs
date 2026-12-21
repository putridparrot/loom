using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks.Git;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers Loom's git tasks: git-clone, git-checkout, git-info, git-tag, git-push.</summary>
    public static IServiceCollection AddGitTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, GitCloneTask>()
        .AddSingleton<ITask, GitCheckoutTask>()
        .AddSingleton<ITask, GitInfoTask>()
        .AddSingleton<ITask, GitTagTask>()
        .AddSingleton<ITask, GitPushTask>();
}
