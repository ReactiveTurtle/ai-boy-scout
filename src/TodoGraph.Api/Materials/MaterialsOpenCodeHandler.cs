using ModuleContracts.Sessions.Transport;

namespace TodoGraph.Api.Materials;

/// <summary>Native read-only V2 transport using the same authenticated shared service as TodoGraph.</summary>
public sealed class MaterialsOpenCodeHandler(ISessionTransport transport) : HttpMessageHandler
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly List<INativeSessionConnection> connections = [];
    private INativeSessionConnection? connection;
    private DateTime registrationTime;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Material collection is read-only.");
        await gate.WaitAsync(ct);
        INativeSessionConnection current;
        try
        {
            var changed = File.GetLastWriteTimeUtc(transport.RegistrationPath);
            if (connection is null || registrationTime != changed)
            {
                try { connection = await transport.ConnectAsync(ct); }
                catch (InvalidOperationException error) { throw new HttpRequestException("OpenCode unavailable.", error); }
                connections.Add(connection);
                registrationTime = changed;
            }
            current = connection;
        }
        finally { gate.Release(); }
        using var forward = new HttpRequestMessage(HttpMethod.Get, new Uri(current.Client.BaseAddress!, request.RequestUri!.PathAndQuery));
        return await current.Client.SendAsync(forward, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { foreach (var item in connections) item.Dispose(); gate.Dispose(); }
        base.Dispose(disposing);
    }
}
