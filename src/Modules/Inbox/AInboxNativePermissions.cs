using System.Net.Http.Json;
using ModuleContracts.Inbox;

namespace Inbox;

public sealed class AInboxNativePermissions(Func<HttpClient>? createClient = null) : IInboxNativePermissions
{
    public async Task<IReadOnlyList<InboxNativePermission>> ListAsync(string sessionId, CancellationToken token)
    {
        using var client = createClient?.Invoke() ?? AInbox.Client();
        return await client.GetFromJsonAsync<InboxNativePermission[]>(Path(sessionId), token) ?? throw new IOException("AInbox не вернул запросы разрешений.");
    }
    public async Task<InboxNativePermission> ReplyAsync(string sessionId, long id, string decision, CancellationToken token)
    {
        if (id <= 0 || decision is not ("once" or "reject" or "reconcile")) throw new ArgumentException("Нужно явное решение либо сверка исходного решения по конкретному запросу.");
        using var client = createClient?.Invoke() ?? AInbox.Client();
        using var response = await client.PostAsJsonAsync(Path(sessionId) + "/" + id + "/reply", new { decision }, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InboxNativePermission>(token) ?? throw new IOException("Ответ AInbox не подтверждён. Сверьте исходный запрос.");
    }
    private static string Path(string sessionId) => "v1/native/sessions/" + Uri.EscapeDataString(sessionId) + "/permissions";
}
