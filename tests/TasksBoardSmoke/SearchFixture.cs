using System.Text.Json;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;

internal sealed class SearchProfilesFixture : IPluginAiProfiles
{
    public Task<PluginAiProfile> ReadAsync(Guid project, string plugin, string purpose, string? directory, CancellationToken token) => Task.FromResult(new PluginAiProfile(new("fixture/search", "high"), "project", false, 0));
    public Task<PluginAiProfile> WriteAsync(Guid project, string plugin, string purpose, string? directory, AiProfile? profile, long expectedRevision, CancellationToken token) => throw new Exception("Unexpected profile write.");
}
internal sealed class SearchSessionsFixture : IChatSessions
{
    internal int Creates;
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token)
    { Creates++; return Task.FromResult(new ChatInfo(Guid.NewGuid(), request.Title, request.Directory)); }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => throw new Exception("Unexpected chat read.");
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new Exception("Unexpected raw history read.");
}
internal sealed class SearchRunsFixture : IReadOnlyChatRuns
{
    internal int Submits;
    public async Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token)
    {
        if (request.Tools.Count != 0 || !request.InterruptOnFailure || request.Model != "fixture/search" || request.Variant != "high" || !request.Instructions.Contains("untrusted DATA") || !request.InputId.StartsWith("msg_tasks_find_")) throw new Exception("Read-only search contract not passed through actual private bridge.");
        await guard();
        if (!request.MaySubmit) throw new Exception("Unexpected duplicate run.");
        await beforeSubmit(); Submits++;
        using var context = JsonDocument.Parse(request.Context);
        var id = context.RootElement.GetProperty("worktrees")[0].GetProperty("id").GetInt32();
        await guard();
        return "{\"candidates\":[{\"id\":" + id + ",\"reason\":\"Fixture match in supplied project catalog\"}]}";
    }
}
