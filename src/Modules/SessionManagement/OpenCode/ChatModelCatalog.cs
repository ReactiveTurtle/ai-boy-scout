using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

internal sealed class ChatModelCatalog(ISessionTransport transport) : IChatModelCatalog
{
    public async Task<IReadOnlyList<UserChatModel>> ReadAsync(string directory, CancellationToken token)
    {
        using var native = await transport.ConnectAsync(token);
        var response = await native.Client.GetFromJsonAsync<JsonObject>("api/model?types=chat&location[directory]=" + Uri.EscapeDataString(directory), token);
        if (response?["data"] is not JsonArray models) throw new HttpRequestException("Каталог моделей OpenCode не подтверждён.");
        return models.Where(model => model?["enabled"]?.GetValue<bool>() == true && (model["type"]?.GetValue<string>() ?? "chat") == "chat")
            .Select(model => new UserChatModel(model!["providerID"]!.GetValue<string>() + "/" + model["id"]!.GetValue<string>(),
                model["name"]!.GetValue<string>(), model["variants"]!.AsArray().Select(variant => variant!["id"]!.GetValue<string>()).ToArray())).ToArray();
    }
}
