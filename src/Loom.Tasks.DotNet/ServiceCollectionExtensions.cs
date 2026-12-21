using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks.DotNet;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers Loom's .NET SDK tasks: dotnet-restore, dotnet-build, dotnet-test, dotnet-pack, dotnet-publish, nuget-push, dotnet-format, dotnet-tool-restore.</summary>
    public static IServiceCollection AddDotNetTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, DotNetRestoreTask>()
        .AddSingleton<ITask, DotNetBuildTask>()
        .AddSingleton<ITask, DotNetTestTask>()
        .AddSingleton<ITask, DotNetPackTask>()
        .AddSingleton<ITask, DotNetPublishTask>()
        .AddSingleton<ITask, NuGetPushTask>()
        .AddSingleton<ITask, DotNetFormatTask>()
        .AddSingleton<ITask, DotNetToolRestoreTask>();
}
