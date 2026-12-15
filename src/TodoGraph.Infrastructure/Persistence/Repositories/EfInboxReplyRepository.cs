using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Inbox;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed class EfInboxReplyRepository(TodoGraphDbContext db) : IInboxReplyRepository
{
    public async Task RecordAsync(InboxRequestReply reply, CancellationToken cancellationToken)
    {
        var id = Key(reply.Request);
        if (await db.InboxReplies.AnyAsync(item => item.Id == id, cancellationToken)) return;
        db.InboxReplies.Add(new InboxReplyRecord { Id = id, ReplyJson = JsonSerializer.Serialize(reply) });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<InboxRequestReply?> FindAsync(InboxRequestIdentity request, CancellationToken cancellationToken)
    {
        var id = Key(request);
        var json = await db.InboxReplies.AsNoTracking().Where(item => item.Id == id).Select(item => item.ReplyJson).SingleOrDefaultAsync(cancellationToken);
        return json is null ? null : JsonSerializer.Deserialize<InboxRequestReply>(json);
    }

    private static string Key(InboxRequestIdentity request) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
}
