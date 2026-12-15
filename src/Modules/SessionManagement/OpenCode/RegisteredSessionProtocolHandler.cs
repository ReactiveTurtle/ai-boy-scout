using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

// Temporary host bridge: all existing internal creation consumers are registered without
// silently replacing native IDs in persisted task/feedback entities. Other wire operations
// keep the existing adapter until the explicit internal-ChatId entity migration.
public sealed class RegisteredSessionProtocolHandler : DelegatingHandler
{
    private readonly IRegisteredSessionFactory sessions;
    public RegisteredSessionProtocolHandler(IRegisteredSessionFactory sessions, string registrationPath)
    {
        this.sessions = sessions;
        InnerHandler = new OpenCodeV2ProtocolHandler(registrationPath);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath.Trim('/') != "session")
            return await base.SendAsync(request, token);
        var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!.AsObject();
        var directory = query.TryGetValue("directory", out var value) ? value.ToString() : null;
        try
        {
            var session = await sessions.CreateNativeAsync(OpenCodeV2ProtocolHandler.SessionCreatePayload(body, directory), token);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(OpenCodeV2ProtocolHandler.Session(session)) };
        }
        catch (HttpRequestException error)
        {
            return new(error.StatusCode ?? HttpStatusCode.ServiceUnavailable) { Content = JsonContent.Create(new { message = "OpenCode session creation failed." }) };
        }
    }
}
