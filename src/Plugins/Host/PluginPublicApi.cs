using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

internal sealed class PluginPublicApi(PluginCatalog catalog, IPluginProjectSettings settings, IPluginProjectContext projects, IServer server) : IPluginPublicApi
{
    public Task<JsonObject> CatalogAsync(Guid? projectId, CancellationToken token) => CatalogAsync(null, projectId, token);
    public Task<JsonObject> DescribeAsync(string pluginId, Guid? projectId, CancellationToken token) => DescribeAsync(null, pluginId, projectId, token);
    public Task<JsonObject> ReadAsync(string pluginId, string operationId, string contractVersion, Guid? projectId, JsonObject arguments, CancellationToken token) =>
        ReadAsync(null, pluginId, operationId, contractVersion, projectId, PluginPublicApiDeclaration.SnapshotArguments(arguments), token);
    public Task<JsonObject> CommandAsync(string pluginId, string operationId, string contractVersion, Guid projectId, JsonObject arguments, JsonElement input, CancellationToken token) =>
        throw new UnauthorizedAccessException("Public commands require the installed caller-bound plugin SDK, not a root/model/HTTP invocation.");

    internal Task<JsonObject> CommandAsync(string caller, string pluginId, string operationId, string contractVersion, Guid projectId, JsonObject arguments, JsonElement input, CancellationToken token)
    {
        // Capture synchronously before any await: the caller may dispose its JsonDocument immediately.
        var body = PluginPublicCommand.Capture(input);
        var capturedArguments = PluginPublicApiDeclaration.SnapshotArguments(arguments);
        return InvokeAsync(caller, pluginId, operationId, contractVersion, projectId, capturedArguments, body, token);
    }

    private async Task ContextAsync(string? caller, Guid? projectId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty) throw new ArgumentException("ProjectId must not be empty.");
        if (projectId is { } project) await projects.RepositoryAsync(project, token);
        await catalog.DemandPublicCallerAsync(caller, projectId, settings, token);
    }
    internal async Task<JsonObject> CatalogAsync(string? caller, Guid? projectId, CancellationToken token)
    {
        await ContextAsync(caller, projectId, token);
        var plugins = new JsonArray();
        foreach (var manifest in catalog.PublicManifests(projectId)) plugins.Add(await SummaryAsync(manifest, projectId, token));
        return new JsonObject { ["plugins"] = plugins, ["slots"] = PluginUiSlots.Catalog(), ["limits"] = Limits(),
            ["notice"] = "Discovery is not permission, installation or activation. Public APIs are declared by owners, never inferred from internal endpoints." };
    }
    internal async Task<JsonObject> DescribeAsync(string? caller, string pluginId, Guid? projectId, CancellationToken token)
    {
        await ContextAsync(caller, projectId, token); var manifest = catalog.PublicManifest(pluginId);
        if (catalog.OwnerProjectId(pluginId) is { } owner && owner != projectId) throw new UnauthorizedAccessException("Plugin is only available in its owner project.");
        var result = await SummaryAsync(manifest, projectId, token);
        // Manifest DOM is host-parsed JSON. Detach to prevent consumers mutating authoritative metadata.
        result["api"] = manifest.Api?.DeepClone();
        result["launchCommands"] = JsonSerializer.SerializeToNode(ApplicationLaunchCommandContracts.Snapshot(manifest), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        result["dependencies"] = new JsonArray((manifest.Dependencies ?? []).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        result["contributions"] = PluginUiSlots.ProjectContributions(manifest);
        result["limits"] = Limits(); return result;
    }
    private async Task<JsonObject> SummaryAsync(PluginManifest manifest, Guid? projectId, CancellationToken token)
    {
        var reason = await catalog.PublicUnavailableAsync(manifest.Id, projectId, settings, token);
        var slots = (manifest.Contributions ?? []).Where(ui => !string.IsNullOrEmpty(ui.Slot)).GroupBy(ui => ui.Slot, StringComparer.Ordinal).OrderBy(slot => slot.Key, StringComparer.Ordinal).ToArray();
        return new JsonObject { ["id"] = manifest.Id, ["name"] = manifest.Name, ["icon"] = manifest.Icon, ["version"] = manifest.Version,
            ["ownerProjectId"] = catalog.OwnerProjectId(manifest.Id)?.ToString(), ["available"] = reason is null, ["reason"] = reason,
            ["contractVersion"] = manifest.Api?["contractVersion"]?.GetValue<string>(),
            ["contributionSlots"] = new JsonArray(slots.Select(slot => (JsonNode?)JsonValue.Create(slot.Key)).ToArray()),
            ["optionalInformationSlots"] = new JsonArray(slots.Where(slot => slot.All(ui => ui.OptionalInformation)).Select(slot => (JsonNode?)JsonValue.Create(slot.Key)).ToArray()) };
    }
    internal async Task<JsonObject> ReadAsync(string? caller, string pluginId, string operationId, string contractVersion, Guid? projectId, JsonObject arguments, CancellationToken token)
        => await InvokeAsync(caller, pluginId, operationId, contractVersion, projectId, arguments, null, token);

    private async Task<JsonObject> InvokeAsync(string? caller, string pluginId, string operationId, string contractVersion, Guid? projectId, JsonObject arguments, PluginPublicCommand? command, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(PluginPublicApiDeclaration.DeadlineSeconds));
        await ContextAsync(caller, projectId, deadline.Token);
        var reason = await catalog.PublicUnavailableAsync(pluginId, projectId, settings, deadline.Token);
        if (reason is not null) throw new UnauthorizedAccessException(reason);
        var manifest = catalog.PublicManifest(pluginId);
        var operation = PluginCatalog.DemandPublicOperation(manifest, operationId, contractVersion, projectId, command is not null);
        var relative = PluginPublicApiDeclaration.Bind(operation, projectId, arguments);
        var route = relative.Split('?')[0];
        if (route == "/assets" || route.StartsWith("/assets/", StringComparison.Ordinal) ||
            System.Text.RegularExpressions.Regex.IsMatch(route, "^/projects/[^/]+/ai-profiles/[^/]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Host-reserved assets/preferences routes are not plugin-owned public operations; declare a private plugin API route.");
        var origin = server.Features.Get<IServerAddressesFeature>()?.Addresses.Select(address => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null)
            .FirstOrDefault(uri => uri is { IsLoopback: true } && uri.Scheme is "http" or "https")
            ?? throw new InvalidOperationException("Host has no published loopback HTTP address; restore the normal host listener. No caller URL or direct DI fallback is allowed.");
        var key = catalog.RegisterPublicCall(new(pluginId, operationId, contractVersion, projectId, caller, relative, operation.ToJsonString(),
            DateTimeOffset.UtcNow.AddSeconds(PluginPublicApiDeclaration.DeadlineSeconds), command?.RequestId, command?.Bytes.Length ?? 0, command?.Digest));
        var mayHaveExecuted = false;
        try
        {
            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, MaxResponseHeadersLength = 16 };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(command is null ? HttpMethod.Get : HttpMethod.Post, new Uri(origin, "/api/plugins/" + pluginId + relative));
            request.Headers.Add(command is null ? PluginCatalog.PublicReadHeader : PluginCatalog.PublicCommandHeader, key); // no cookies, caller headers, proxy or redirects
            if (command is not null)
            {
                request.Content = new ByteArrayContent(command.Bytes);
                request.Content.Headers.ContentType = new("application/json");
            }
            deadline.Token.ThrowIfCancellationRequested();
            mayHaveExecuted = command is not null; // No replacement POST after an uncertain send, even on cancellation.
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var limit = caller is not null && command is null && operation["largeRead"]?.GetValue<bool>() == true
                ? PluginPublicApiDeclaration.LargeReadBytes : PluginPublicApiDeclaration.ResponseBytes;
            InvalidOperationException TooLarge() => new($"Public API response exceeds {limit / 1048576} MiB.");
            if (response.Content.Headers.ContentLength > limit) throw TooLarge();
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType != "application/json" && !(mediaType?.EndsWith("+json", StringComparison.OrdinalIgnoreCase) ?? false)) throw new InvalidOperationException("Public API returned a non-JSON response (HTTP " + (int)response.StatusCode + "); redirects are not followed.");
            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token); using var output = new MemoryStream();
            var buffer = new byte[8192]; int read;
            while ((read = await input.ReadAsync(buffer, deadline.Token)) != 0)
            { if (output.Length + read > limit) throw TooLarge(); await output.WriteAsync(buffer.AsMemory(0, read), deadline.Token); }
            JsonNode? body;
            try { body = JsonNode.Parse(output.ToArray(), documentOptions: new JsonDocumentOptions { MaxDepth = 32 }); }
            catch (JsonException) { throw new InvalidOperationException("Public API returned malformed or excessively nested JSON (HTTP " + (int)response.StatusCode + ")."); }
            deadline.Token.ThrowIfCancellationRequested();
            var result = new JsonObject { ["pluginId"] = pluginId, ["operationId"] = operationId, ["contractVersion"] = contractVersion, ["statusCode"] = (int)response.StatusCode, ["body"] = body };
            if (command is not null) result["requestId"] = command.RequestId.ToString();
            return result;
        }
        catch (Exception error) when (mayHaveExecuted && (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or JsonException))
        { throw new PluginCommandOutcomeUnknownException(pluginId, operationId, contractVersion, projectId!.Value, command!.RequestId); }
        finally { catalog.ForgetPublicCall(key); }
    }
    private static JsonObject Limits() => new() { ["manifestBytes"] = PluginPublicApiDeclaration.ManifestBytes, ["operations"] = 64, ["parametersPerOperation"] = 32,
        ["argumentsBytes"] = PluginPublicApiDeclaration.ArgumentsBytes, ["responseBytes"] = PluginPublicApiDeclaration.ResponseBytes, ["deadlineSeconds"] = PluginPublicApiDeclaration.DeadlineSeconds,
        ["installedCallerLargeReadBytes"] = PluginPublicApiDeclaration.LargeReadBytes,
        ["controlledMethods"] = new JsonArray("GET"), ["requiresExplicitReadOnly"] = true, ["supportedPermissions"] = new JsonArray(),
        ["controlledCommandMethods"] = new JsonArray("POST"), ["commandCallerBound"] = true, ["commandProjectRequired"] = true,
        ["commandBytes"] = PluginPublicApiDeclaration.CommandBytes, ["commandDepth"] = PluginPublicApiDeclaration.CommandDepth,
        ["hostAdmissionContracts"] = new JsonArray("application-command-v1"),
        ["launchCommandContracts"] = new JsonArray(ModuleContracts.Applications.ApplicationLaunchCommands.ContractId),
        ["hostAdmissionNotice"] = "Parser/enforcement support, not runtime provider availability or consent. A missing host admission implementation refuses before callback; no plugin import or fallback.",
        ["commandAdmission"] = "Installed caller SDK only; explicit readOnly=false/requestSchema/UUID requestId. Transport is not user consent, durable deduplication or proof of completion; reconcile unknown outcomes with the owner, never retry automatically.",
        ["schemaKeywords"] = new JsonArray("type", "description", "properties", "required", "items", "enum", "format", "additionalProperties"),
        ["schemaDepth"] = 8, ["schemaProperties"] = 64, ["schemaEnumValues"] = 64, ["pathCharacters"] = 1024, ["argumentCharacters"] = 4096,
        ["projectBinding"] = "projectId is supplied from host context to the path, never from arguments; its explicit parameter declaration is optional.",
        ["schemaValidation"] = "Bounded declaration subset and primitive parameter type binding only; response schemas are descriptive, not full JSON Schema validation." };
}

// Identity is injected by the private host from the installed manifest, never from a parameter.
internal sealed class IsolatedPluginPublicApi(IsolatedHostScope scope, string caller) : IPluginPublicApi
{
    private PluginPublicApi Host => scope.Resolve<IPluginPublicApi>() as PluginPublicApi ?? throw new InvalidOperationException("Host public API capability is unavailable.");
    public Task<JsonObject> CatalogAsync(Guid? projectId, CancellationToken token) => Host.CatalogAsync(caller, projectId, token);
    public Task<JsonObject> DescribeAsync(string pluginId, Guid? projectId, CancellationToken token) => Host.DescribeAsync(caller, pluginId, projectId, token);
    public Task<JsonObject> ReadAsync(string pluginId, string operationId, string contractVersion, Guid? projectId, JsonObject arguments, CancellationToken token) => Host.ReadAsync(caller, pluginId, operationId, contractVersion, projectId, PluginPublicApiDeclaration.SnapshotArguments(arguments), token);
    public Task<JsonObject> CommandAsync(string pluginId, string operationId, string contractVersion, Guid projectId, JsonObject arguments, JsonElement input, CancellationToken token) => Host.CommandAsync(caller, pluginId, operationId, contractVersion, projectId, arguments, input, token);
}

internal static class PluginPublicApiEndpoints
{
    internal static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/plugin-catalog");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; http.Response.Headers.CacheControl = "no-store";
            if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) || http.Request.Headers.TryGetValue("Origin", out var raw) &&
                (!Uri.TryCreate(raw, UriKind.Absolute, out var origin) || !origin.IsLoopback || !origin.Authority.Equals(http.Request.Host.Value, StringComparison.OrdinalIgnoreCase))) return Results.StatusCode(403);
            try { return await next(context); }
            catch (KeyNotFoundException error) { return Results.NotFound(new { error = error.Message }); }
            catch (UnauthorizedAccessException error) { return Results.Json(new { code = "PluginPublicApiUnavailable", error = error.Message }, statusCode: 403); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        });
        group.MapGet("", async (Guid? projectId, IPluginPublicApi api, CancellationToken token) => Results.Json(await api.CatalogAsync(projectId, token)));
        group.MapGet("/{pluginId}", async (string pluginId, Guid? projectId, IPluginPublicApi api, CancellationToken token) => Results.Json(await api.DescribeAsync(pluginId, projectId, token)));
    }
}
