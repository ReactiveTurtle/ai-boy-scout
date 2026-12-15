using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitChangesPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CommentActionRequest(Guid RequestId, string Action, long ExpectedRevision, long ReplySequence,
    string Text, string Model, string? Variant = null, Guid? ExpectedRunId = null);
public sealed record CommentActionEntry(CommentActionRequest Request, DateTimeOffset CreatedAt, CommentReviewProposal Proposal,
    string? ConversationJson, JsonObject? Receipt = null, string? Error = null);
public sealed record CommentActions(IReadOnlyList<CommentActionEntry> Items);

/// <summary>Plugin-owned action intents/receipts remain at their original durable Git-common-dir address.
/// Comments/AI answers now belong to the same plugin's SQLite store; existing discussion files are not moved or rewritten.</summary>
public sealed class CommentWorkflowStore(IPluginProjectContext projects)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = ChangesJsonContext.Default };
    public async Task<string> FileAsync(Guid projectId, Guid commentId, CancellationToken token)
    {
        var root = await projects.RepositoryAsync(projectId, token);
        var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        return Path.Combine(PluginGit.DataDirectory(common, "git-changes/" + projectId.ToString("N") + "/discussions"), commentId.ToString("N") + ".json");
    }
    public CommentActions Read(string file)
    {
        PluginGit.DemandPlain(file);
        if (!File.Exists(file)) return new([]);
        if (new FileInfo(file).Length > 64 * 1024 * 1024) throw new InvalidOperationException("История обсуждения больше 64 МиБ; неполные данные не используются.");
        try { return JsonSerializer.Deserialize<CommentActions>(File.ReadAllText(file), Json) ?? throw new IOException("Пустая история обсуждения."); }
        catch (JsonException) { throw new IOException("История обсуждения повреждена; она не перезаписана."); }
    }
    public FileStream Lease(string file)
    {
        var directory = Path.GetDirectoryName(file)!;
        PluginGit.DemandPlain(directory); Directory.CreateDirectory(directory); PluginGit.DemandPlain(directory);
        PluginGit.DemandPlain(file + ".lock");
        try { return new(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new InvalidOperationException("Не удалось получить блокировку обсуждения. Возможно, оно уже обновляется: " + error.Message, error); }
    }
    public async Task WriteAsync(string file, CommentActions actions, CancellationToken token)
    {
        if (actions.Items.Count > 256) throw new InvalidOperationException("Достигнут лимит 256 действий обсуждения; история не обрезана.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(actions, Json);
        if (bytes.Length > 64 * 1024 * 1024) throw new InvalidOperationException("История обсуждения больше 64 МиБ; прежние данные сохранены.");
        PluginGit.DemandPlain(file); var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await stream.WriteAsync(bytes, token); stream.Flush(true); }
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
