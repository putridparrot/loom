using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks.Git;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers Loom's git tasks: git-clone, git-checkout.</summary>
    public static IServiceCollection AddGitTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, GitCloneTask>()
        .AddSingleton<ITask, GitCheckoutTask>();
}
