using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions.Transport;

namespace TodoGraph.Api.OpenCode;

internal static class AgentSessionGuards
{
    internal static async Task DemandDenyAll(IRegisteredChatConnection native, CancellationToken token)
    {
        var metadata = await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(native.NativeSessionId), token);
        if (metadata?["data"]?["id"]?.GetValue<string>() != native.NativeSessionId ||
            metadata["data"]?["permissions"] is not JsonArray permissions || permissions.Count != 1 ||
            permissions[0]?["action"]?.GetValue<string>() != "*" || permissions[0]?["resource"]?.GetValue<string>() != "*" ||
            permissions[0]?["effect"]?.GetValue<string>() != "deny")
            throw new UnauthorizedAccessException("Полномочия read-only чата изменены. Новые права не принимаются и не перезаписываются автоматически.");
    }
}
