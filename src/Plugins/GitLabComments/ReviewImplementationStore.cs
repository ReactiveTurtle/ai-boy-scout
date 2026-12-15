using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewFixRequest(Guid RequestId, Guid ReviewId, string Directory, string ExpectedWorktreeRevision,
    string ExpectedWorktreeToken, Guid? ExpectedRunId, string Model, string? Variant, string Text);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewFixControl(Guid RequestId, string Action, int ExpectedRevision);
public sealed record AcceptedReviewProposal(Guid SubscriptionId, Guid ReviewId, string DiscussionId, string Version,
    string Binding, string Reply, string ContextJson, string Directory, string WorktreeRevision, string WorktreeToken, string WorkingChanges);
public sealed record ReviewFixEntry(ReviewFixRequest Request, AcceptedReviewProposal Proposal, DateTimeOffset CreatedAt,
    JsonObject? Receipt = null, string? Error = null);

/// <summary>Plugin-owned explicit acceptance intents. Execution stays in the host assignment queue.</summary>
public sealed class ReviewImplementationStore(ReviewStore reviews)
{
    public static readonly JsonSerializerOptions Json = CommentsJson.Options;
    private const int MaximumActions = 256;
    private const int MaximumBytes = 64 * 1024 * 1024;
    private string FileFor(Guid projectId, Guid subscriptionId) => Path.Combine(reviews.Root, "review-actions", projectId.ToString("N"), subscriptionId.ToString("N") + ".json");
    public IReadOnlyList<ReviewFixEntry> Read(Guid projectId, Guid subscriptionId)
    {
        var file = FileFor(projectId, subscriptionId); PluginGit.DemandPlain(file);
        if (!File.Exists(file)) return [];
        try { return JsonSerializer.Deserialize<ReviewFixEntry[]>(ReviewStore.ReadSnapshot(file, MaximumBytes, "История принятия превышает 64 МиБ; она не обрезана."), Json) ?? throw new IOException("Пустая история принятия."); }
        catch (JsonException) { throw new IOException("История принятия повреждена; новые поручения не создаются."); }
    }
    public FileStream Lease(Guid projectId, Guid subscriptionId)
    {
        var file = FileFor(projectId, subscriptionId); PluginGit.DemandPlain(file); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try { return new(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Принятие предложения уже выполняется. Проверьте исходный запрос."); }
    }
    public async Task Write(Guid projectId, Guid subscriptionId, IReadOnlyList<ReviewFixEntry> entries, CancellationToken token)
    {
        if (entries.Count > MaximumActions) throw new InvalidOperationException("Достигнут лимит 256 принятий для MR; история сохранена.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entries, Json);
        if (bytes.Length > MaximumBytes) throw new InvalidOperationException("История принятия превышает 64 МиБ; она не обрезана.");
        var file = FileFor(projectId, subscriptionId); PluginGit.DemandPlain(file); var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await stream.WriteAsync(bytes, token); await stream.FlushAsync(token); stream.Flush(true); }
            ReviewStore.PublishSnapshot(temporary, file);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
