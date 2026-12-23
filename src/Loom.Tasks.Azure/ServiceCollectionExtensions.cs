using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks.Azure;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers Loom's Azure tasks: azure-login and acr-login.</summary>
    public static IServiceCollection AddAzureTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, AzureLoginTask>()
        .AddSingleton<ITask, AcrLoginTask>();
}
