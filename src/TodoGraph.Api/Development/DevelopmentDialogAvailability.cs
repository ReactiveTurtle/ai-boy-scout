using ModuleContracts.Plugins;

namespace TodoGraph.Api.Development;

public static class DevelopmentDialogAvailability
{
    public const string PluginId = "development-chat";
    public static async Task<bool> EnabledAsync(IServiceProvider services, Guid projectId, CancellationToken token) =>
        services.GetService<IDevelopmentChatFeature>() is not null && services.GetService<IPluginProjectAvailability>() is { } availability &&
        await availability.EnabledAsync(PluginId, projectId, token);
}
