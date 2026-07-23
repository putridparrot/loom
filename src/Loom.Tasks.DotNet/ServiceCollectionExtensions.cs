using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks.DotNet;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers Loom's .NET SDK tasks: dotnet-build, dotnet-test.</summary>
    public static IServiceCollection AddDotNetTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, DotNetBuildTask>()
        .AddSingleton<ITask, DotNetTestTask>();
}
