using System.Text.Json.Nodes;

namespace TodoGraph.Api.Workshop;

public sealed partial class WorkshopFileTools
{
    public Task<JsonObject> RuntimeCatalogAsync(string? pluginId, Guid? projectId, CancellationToken token) =>
        PublicReadAsync(ct => pluginId is null ? publicApi!.CatalogAsync(projectId, ct) : publicApi!.DescribeAsync(pluginId, projectId, ct), token);
    public Task<JsonObject> ApiReadAsync(string pluginId, string operationId, string contractVersion, Guid? projectId, JsonObject arguments, CancellationToken token) =>
        PublicReadAsync(ct => publicApi!.ReadAsync(pluginId, operationId, contractVersion, projectId, (JsonObject)arguments.DeepClone(), ct), token);
    private async Task<JsonObject> PublicReadAsync(Func<CancellationToken, Task<JsonObject>> read, CancellationToken token)
    {
        if (toolVersion != WorkshopPluginDiscovery.CurrentVersion || publicApi is null)
            throw new UnauthorizedAccessException("Публичные runtime-инструменты не закреплены в этом поручении; source-каталог не даёт runtime-доступ.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, stopped.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var lease = await Enter(deadline.Token);
        try
        {
            var result = await read(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            return (JsonObject)result.DeepClone();
        }
        finally { gate.Release(); }
    }
}
