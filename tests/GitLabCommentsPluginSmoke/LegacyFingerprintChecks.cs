using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class LegacyFingerprintChecks
{
    // The old serializer used default/PascalCase options, not HTTP camelCase options.
    internal static void Check(JsonElement subscription)
    {
        var snapshot = subscription.GetProperty("snapshot");
        var binding = Digest(JsonSerializer.Serialize(new
        {
            Url = snapshot.GetProperty("url").GetString(), ProjectId = snapshot.GetProperty("projectId").GetInt64(), Iid = snapshot.GetProperty("iid").GetInt64(),
            SourceBranch = snapshot.GetProperty("sourceBranch").GetString(), TargetBranch = snapshot.GetProperty("targetBranch").GetString(),
            HeadSha = snapshot.GetProperty("headSha").GetString(), State = snapshot.GetProperty("state").GetString()
        }));
        if (subscription.GetProperty("reviewBinding").GetString() != binding) throw new Exception("Generated JSON changed the legacy MR binding fingerprint");
        foreach (var discussion in snapshot.GetProperty("discussions").EnumerateArray())
        {
            var version = Digest(JsonSerializer.Serialize(discussion.GetProperty("notes").EnumerateArray().Select(note => new
            {
                Id = note.GetProperty("id").GetInt64(), AuthorId = note.GetProperty("authorId").GetInt64(), Author = note.GetProperty("author").GetString(),
                Body = note.GetProperty("body").GetString(), CreatedAt = note.GetProperty("createdAt").GetDateTimeOffset(), UpdatedAt = note.GetProperty("updatedAt").GetDateTimeOffset(),
                Position = note.GetProperty("position").ValueKind == JsonValueKind.Null ? (JsonElement?)null : note.GetProperty("position")
            })));
            if (discussion.GetProperty("version").GetString() != version) throw new Exception("Generated JSON changed the legacy discussion version fingerprint");
        }
    }
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
