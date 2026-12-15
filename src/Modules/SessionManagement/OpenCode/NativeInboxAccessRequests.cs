using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

internal sealed class NativeInboxAccessRequests(ISessionTransport transport) : IInboxAccessRequests
{
    public async Task<InboxAccessResult> RequestAsync(RequestInboxAccess request, CancellationToken token)
    {
        using var connection = await transport.ConnectAsync(token);
        // No policy patch, saved approval, agent override or execution. Native deny stays deny;
        // native ask creates an owned pending request, visible to the ordinary Inbox event adapter.
        using var response = await connection.Client.PostAsJsonAsync(
            "api/session/" + Uri.EscapeDataString(request.SessionId) + "/permission",
            new { action = request.Action, resources = request.Resources, save = Array.Empty<string>(),
                metadata = new { reason = request.Reason, source = "inbox-api" } }, token);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new KeyNotFoundException("Сессия OpenCode не найдена.");
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var data = body.RootElement.GetProperty("data");
        return new(request.SessionId, data.GetProperty("id").GetString()!, data.GetProperty("effect").GetString()!);
    }
}
