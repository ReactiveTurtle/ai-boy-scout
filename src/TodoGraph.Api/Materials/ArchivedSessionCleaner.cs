using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;

namespace TodoGraph.Api.Materials;

/// <summary>Deletes only individually captured IDs; never discovers/deletes new children during deletion.</summary>
public sealed class ArchivedSessionCleaner(HttpClient client, IOptions<OpenCodeServerOptions> options)
{
    public async Task DeleteAsync(MaterialSession session, CancellationToken ct)
    {
        if (!MaterialsJson.ValidSession(session.SessionId)) throw new InvalidOperationException("Invalid archived session identity.");
        client.BaseAddress ??= options.Value.BaseUri;
        using var response = await client.DeleteAsync($"session/{session.SessionId}?directory={Uri.EscapeDataString(session.Directory ?? "")}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        response.EnsureSuccessStatusCode();
        if (!await response.Content.ReadFromJsonAsync<bool>(ct)) throw new InvalidOperationException("Session deletion was not acknowledged.");
    }
}
