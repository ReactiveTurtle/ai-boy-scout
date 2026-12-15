using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModuleContracts.Inbox;
using Microsoft.AspNetCore.DataProtection;

namespace Inbox;

public sealed class AInbox : IInboxNotifications
{
    public static string Profile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "ainbox.json");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static HttpClient Client()
    {
        var p = JsonSerializer.Deserialize<ProfileData>(File.ReadAllText(Profile), Json)!;
        var uri = new Uri(p.Url);
        if (!uri.IsLoopback) throw new IOException("Неверный адрес AInbox.");
        var key = Protector().Unprotect(p.Key);
        var c = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return c;
    }
    public async Task<PublishInboxNotificationResult> PublishAsync(PublishInboxNotification r, CancellationToken t)
    {
        using var c=Client();
        using var response=await c.PostAsJsonAsync("v1/notifications", new {externalId=r.Source+":"+r.ExternalId,title=r.Title,message=r.Message,sessionId=r.SessionId},t);
        response.EnsureSuccessStatusCode();
        return new(Map((await response.Content.ReadFromJsonAsync<Entry>(t))!),response.StatusCode==HttpStatusCode.Created);
    }
    public async Task<InboxNotificationPage> ListAsync(bool unreadOnly,int limit,long? before,CancellationToken t)
    {
        using var c=Client(); var entries=new List<Entry>(); long? after=0;
        do {
            var page=await c.GetFromJsonAsync<Page>($"v1/inbox?after={after}&limit=100",t) ?? throw new IOException();
            entries.AddRange(page.Items); after=page.NextAfter;
        }while(after is not null);
        // Workflow waits already have an actionable task card in the feed. Identify
        // their saved notifications through the typed owner API, not text/source guessing.
        var textRequests=(await new AInboxTextRequests().AllAsync(t)).Select(r=>r.Id).ToHashSet();
        textRequests.UnionWith((await new AInboxChoiceRequests().ListAsync(null,t)).Where(r=>r.ExternalId.StartsWith("route:",StringComparison.Ordinal)).Select(r=>r.Id));
        var all=entries.Where(e=>!textRequests.Contains(e.Id)&&(!before.HasValue||e.Id<before)&&(!unreadOnly||e.ReadAtMillis is null)).OrderByDescending(e=>e.Id).ToArray();
        return new(all.Take(limit).Select(Map).ToArray(),all.Length>limit?all[limit-1].Id:null);
    }
    public async Task<InboxNotification?> GetAsync(Guid id,CancellationToken t)
    {
        var page=await ListAsync(false,100,null,t);return page.Items.FirstOrDefault(e=>e.Id==id);
    }
    public async Task<InboxNotification?> MarkReadAsync(Guid id,CancellationToken t)
    {
        using var c=Client();using var response=await c.PutAsync($"v1/notifications/{Number(id)}/read",null,t);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;response.EnsureSuccessStatusCode();return Map((await response.Content.ReadFromJsonAsync<Entry>(t))!);
    }
    internal static Guid Id(long n){var b=new byte[16];BitConverter.GetBytes(n).CopyTo(b,0);b[15]=1;return new(b);}
    internal static long Number(Guid g)=>BitConverter.ToInt64(g.ToByteArray());
    private static InboxNotification Map(Entry e)=>new(e.Id,Id(e.Id),e.Source,e.ExternalId,e.Title,e.Message,e.SessionId,DateTimeOffset.FromUnixTimeMilliseconds(e.CreatedAtMillis),e.ReadAtMillis is {} d?DateTimeOffset.FromUnixTimeMilliseconds(d):null);
    private sealed record ProfileData(string Url,string Key);
    public static void Setup(){var key=Console.ReadLine()!;if(key.Length!=71)throw new IOException();Directory.CreateDirectory(Path.GetDirectoryName(Profile)!);File.WriteAllText(Profile,JsonSerializer.Serialize(new ProfileData("http://127.0.0.1:5218/",Protector().Protect(key)),Json));}
    private static IDataProtector Protector(){return DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(Profile)!,"ainbox-keys")),b=>{if(!OperatingSystem.IsWindows())throw new IOException();b.ProtectKeysWithDpapi();}).CreateProtector("AInbox");}
    public static void Setup(string key) {File.WriteAllText(Profile,JsonSerializer.Serialize(new ProfileData("http://127.0.0.1:5218/",Protector().Protect(key)),Json));}
    private sealed record Page(Entry[] Items,long? NextAfter);
    private sealed record Entry(long Id,string Source,string ExternalId,string Title,string Message,string? SessionId,long CreatedAtMillis,long? ReadAtMillis);
}
