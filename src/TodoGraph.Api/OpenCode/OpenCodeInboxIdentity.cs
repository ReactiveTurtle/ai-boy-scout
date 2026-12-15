using System.Security.Cryptography;
using System.Text.Json;
using TodoGraph.Application.Inbox;

namespace TodoGraph.Api.OpenCode;

internal static class OpenCodeInboxIdentity
{
    public static InboxRequestIdentity For(OpenCodeInboxItem item) => new(item.Id, item.Kind, item.SessionId, item.ProjectDirectory,
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { item.Permission, item.Question }, JsonSerializerOptions.Web))));
}
