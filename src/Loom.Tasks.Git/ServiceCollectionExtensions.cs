using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks.Git;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers Loom's git tasks: git-clone, git-checkout, git-info, git-version, git-tag, git-push, commit-message, changelog-update.</summary>
    public static IServiceCollection AddGitTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, GitCloneTask>()
        .AddSingleton<ITask, GitCheckoutTask>()
        .AddSingleton<ITask, GitInfoTask>()
        .AddSingleton<ITask, GitVersionTask>()
        .AddSingleton<ITask, GitTagTask>()
        .AddSingleton<ITask, GitPushTask>()
        .AddSingleton<ITask, CommitMessageTask>()
        .AddSingleton<ITask, ChangelogUpdateTask>();
}
