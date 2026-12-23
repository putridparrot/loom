using Loom.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Loom.Tasks.Azure;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers Loom's Azure tasks: azure-login, acr-login, acr-build, acr-clean-tags and azure-keyvault-secret.</summary>
    public static IServiceCollection AddAzureTasks(this IServiceCollection services) => services
        .AddSingleton<ITask, AzureLoginTask>()
        .AddSingleton<ITask, AcrLoginTask>()
        .AddSingleton<ITask, AcrBuildTask>()
        .AddSingleton<ITask, AcrCleanTagsTask>()
        .AddSingleton<ITask, KeyVaultSecretTask>();
}
