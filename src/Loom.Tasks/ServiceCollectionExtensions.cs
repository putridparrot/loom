using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers Loom's built-in tasks. A new pluggable task — whether added here or in a
    /// separate assembly — just needs an <see cref="ITask"/> implementation and a matching
    /// <c>AddSingleton&lt;ITask, YourTask&gt;()</c> call; <see cref="TaskRegistry"/> picks it up automatically.
    /// dotnet-build/dotnet-test and git-clone/git-checkout live in their own task-set projects
    /// (<c>Loom.Tasks.DotNet</c>, <c>Loom.Tasks.Git</c>) - see their own <c>AddDotNetTasks()</c>/
    /// <c>AddGitTasks()</c> - so "all tasks for a given domain live in the same place" instead of
    /// piling up in this one project.
    /// </summary>
    public static IServiceCollection AddLoomBuiltInTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, TransformConfigTask>()
        .AddSingleton<ITask, RenderTemplateTask>()
        .AddSingleton<ITask, DockerBuildTask>()
        .AddSingleton<ITask, DockerPushTask>()
        .AddSingleton<ITask, DockerLoginTask>()
        .AddSingleton<ITask, ReplaceInFileTask>()
        .AddSingleton<ITask, XmlPeekTask>()
        .AddSingleton<ITask, XmlPokeTask>()
        .AddSingleton<ITask, JsonPeekTask>()
        .AddSingleton<ITask, JsonPokeTask>()
        .AddSingleton<ITask, ReleaseNotesTask>()
        .AddSingleton<ITask, CiBuildNumberTask>()
        .AddSingleton<ITask, CiBuildTagTask>()
        .AddSingleton<ITask, UnzipTask>()
        .AddSingleton<ITask, WaitForHttpTask>()
        .AddSingleton<ITask, HttpRequestTask>()
        .AddSingleton<ITask, ExecTask>()
        .AddSingleton<ITask, CopyFilesTask>()
        .AddSingleton<ITask, DeleteFilesTask>()
        .AddSingleton<ITask, CleanDirectoryTask>()
        .AddSingleton<ITask, ZipTask>()
        .AddSingleton<ITask, DownloadFileTask>()
        .AddSingleton<ITask, DockerComposeUpTask>()
        .AddSingleton<ITask, DockerComposeDownTask>();
}
