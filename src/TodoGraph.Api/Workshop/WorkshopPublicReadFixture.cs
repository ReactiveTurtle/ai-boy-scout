using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TodoGraph.Api.Workshop;

/// <summary>Data-only bounded profile parser, also compiled into the trusted preflight/container.
/// No plugin types, DI, executable paths, provider IDs or business operations are built into this parser.</summary>
internal sealed record WorkshopPublicReadFixture(JsonObject Provider, IReadOnlyList<WorkshopPublicReadCall> Calls, string RelativeFile)
{
    internal const string Profile = "public-read-json-v1";
    internal const string Sentinel = "$fixtureSentinel";
    internal static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal string ProviderId => Provider["id"]!.GetValue<string>();

    internal static WorkshopPublicReadFixture? Load(string snapshot, string consumerId, Action<string> validateManifest,
        Func<JsonObject, Guid?, JsonObject, string> bind)
    {
        var checksFile = Path.Combine(snapshot, "workshop.checks.json");
        if (!File.Exists(checksFile)) return null;
        var checks = Read(checksFile, 65536);
        Fields(checks, "requests", "publicApis", "assignmentGuard");
        if (!checks.TryGetPropertyValue("publicApis", out var declarations)) return null;
        if (declarations is not JsonArray entries || entries.Count > 1) throw Invalid("Declare at most one bounded JSON provider profile.");
        if (entries.Count == 0) return null;
        var entry = entries[0] as JsonObject ?? throw Invalid("Profile reference must be an object.");
        Fields(entry, "profile", "fixture");
        if (Text(entry, "profile") != Profile) throw new NotSupportedException("Unsupported fixture profile; native/process/export or arbitrary executable fixtures are not covered.");
        var relative = Text(entry, "fixture");
        if (relative.Length > 240 || !Regex.IsMatch(relative, "^[a-zA-Z0-9_./-]+\\.json$", RegexOptions.CultureInvariant) || relative.StartsWith('/') ||
            relative.Split('/').Any(part => part is "" or "." or "..")) throw Invalid("Fixture must be a plain package-relative JSON file.");
        var file = Path.Combine(snapshot, relative.Replace('/', Path.DirectorySeparatorChar));
        for (var current = file; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw Invalid("Fixture symlinks/reparse points are forbidden.");
            if (Path.GetFullPath(current) == Path.GetFullPath(snapshot)) break;
        }
        var data = Read(file, 131072);
        Fields(data, "profile", "provider", "calls");
        if (Text(data, "profile") != Profile) throw new NotSupportedException("Unsupported fixture profile in the current snapshot.");
        var provider = data["provider"] as JsonObject ?? throw Invalid("Provider manifest must be JSON data.");
        Fields(provider, "id", "name", "version", "apiVersion", "runtimeMode", "api", "dependencies", "exports", "contributions");
        var id = Text(provider, "id");
        if (!Regex.IsMatch(id, "^[a-z][a-z0-9-]{1,63}$", RegexOptions.CultureInvariant) || id == consumerId ||
            Text(provider, "name").Length > 200 || !Version.TryParse(Text(provider, "version"), out _) || provider["apiVersion"]?.GetValue<int>() != 1 || Text(provider, "runtimeMode") != "isolated-v1")
            throw Invalid("Invalid/distinct synthetic provider identity, ABI or lifecycle.");
        foreach (var field in new[] { "dependencies", "exports", "contributions" })
            if (provider.TryGetPropertyValue(field, out var value) && (value is not JsonArray array || array.Count != 0))
                throw new NotSupportedException("JSON provider fixtures cover no dependency/export/UI capabilities; those need a separate supported profile.");
        validateManifest(provider.ToJsonString());
        var api = provider["api"] as JsonObject ?? throw Invalid("Provider must declare its public API.");
        var version = Text(api, "contractVersion");
        var operations = api["operations"]!.AsArray().Select(item => item!.AsObject()).ToArray();
        if (operations.Length is < 1 or > 8 || operations.Any(operation => operation["method"]!.GetValue<string>() != "GET" ||
            !operation["readOnly"]!.GetValue<bool>() || operation["permissions"]!.AsArray().Count != 0))
            throw new NotSupportedException("JSON fixtures cover only declared readOnly GET with no unsupported permission or execution capability.");
        if (data["calls"] is not JsonArray calls || calls.Count is < 1 or > 8) throw Invalid("Declare 1–8 bounded request/response expectations.");
        var result = new List<WorkshopPublicReadCall>(); var routes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in calls)
        {
            var call = item as JsonObject ?? throw Invalid("Call expectation must be an object.");
            Fields(call, "operationId", "contractVersion", "projectId", "arguments", "count", "statusCode", "response");
            var operationId = Text(call, "operationId");
            if (Text(call, "contractVersion") != version) throw Invalid("Expectation contractVersion must match its declared provider API.");
            var operation = operations.SingleOrDefault(operation => operation["id"]!.GetValue<string>() == operationId) ?? throw Invalid("Undeclared fixture operation.");
            if (!call.ContainsKey("projectId")) throw Invalid("Expected projectId must be explicit (null for global).");
            Guid? projectId = call["projectId"] is null ? null : Guid.Parse(Text(call, "projectId"));
            if (projectId is not null && projectId != Project || (operation["context"]!.GetValue<string>() == "global") != (projectId is null))
                throw Invalid("Only the explicit owned scratch project or a declared global context is covered.");
            var arguments = call["arguments"] as JsonObject ?? throw Invalid("Expected arguments must be an object.");
            var route = bind(operation, projectId, arguments);
            if (!routes.Add(route)) throw Invalid("Duplicate fixture request expectations are ambiguous.");
            var count = call["count"]?.GetValue<int>() ?? throw Invalid("Explicit expected call count required.");
            var status = call["statusCode"]?.GetValue<int>() ?? throw Invalid("Explicit JSON response status required.");
            if (count is < 1 or > 8 || status is < 200 or > 299 || status == 204) throw Invalid("Call count 1–8 and JSON success status (not 204) only.");
            var response = call["response"];
            if (response is not (JsonObject or JsonArray) || Encoding.UTF8.GetByteCount(response.ToJsonString()) > 32768 || !HasSentinel(response))
                throw Invalid("Each JSON response must be an object/array up to 32 KiB containing the literal $fixtureSentinel string.");
            var responseNodes = 0; ResponseBudget(response, 0, ref responseNodes);
            result.Add(new(operationId, version, projectId, (JsonObject)arguments.DeepClone(), route, count, status, response.DeepClone()));
        }
        if (result.Sum(call => call.Count) > 32 || operations.Any(operation => !result.Any(call => call.OperationId == operation["id"]!.GetValue<string>())))
            throw Invalid("At most 32 calls; every fixture operation needs a covered request expectation.");
        return new((JsonObject)provider.DeepClone(), result, relative);
    }
    private static bool HasSentinel(JsonNode node) => node switch
    {
        JsonValue value => value.TryGetValue<string>(out var text) && text == Sentinel,
        JsonObject obj => obj.Any(item => item.Value is not null && HasSentinel(item.Value)),
        JsonArray array => array.Any(item => item is not null && HasSentinel(item)), _ => false
    };
    private static void ResponseBudget(JsonNode? node, int depth, ref int nodes)
    {
        if (++nodes > 4096 || depth > 16) throw Invalid("Fixture response exceeds 4096 JSON nodes or depth16.");
        if (node is JsonArray array)
        { if (array.Count > 256) throw Invalid("Fixture response arrays are bounded to 256 elements."); foreach (var item in array) ResponseBudget(item, depth + 1, ref nodes); }
        else if (node is JsonObject obj)
        { if (obj.Count > 128) throw Invalid("Fixture response objects are bounded to 128 fields."); foreach (var item in obj) ResponseBudget(item.Value, depth + 1, ref nodes); }
    }
    internal static JsonNode Substitute(JsonNode node, string sentinel) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) && text == Sentinel => JsonValue.Create(sentinel)!,
        JsonObject obj => new JsonObject(obj.Select(item => KeyValuePair.Create(item.Key, item.Value is null ? null : Substitute(item.Value, sentinel)))),
        JsonArray array => new JsonArray(array.Select(item => item is null ? null : Substitute(item, sentinel)).ToArray()),
        _ => node.DeepClone()
    };
    internal static JsonObject Read(string path, int maximum)
    {
        if (new FileInfo(path).Length > maximum) throw Invalid("Fixture data exceeds its byte budget.");
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > maximum) throw Invalid("Fixture data grew beyond its byte budget.");
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
        Unique(document.RootElement);
        return JsonNode.Parse(bytes) as JsonObject ?? throw Invalid("Expected a JSON object.");
    }
    private static void Unique(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        { var names = new HashSet<string>(StringComparer.Ordinal); foreach (var item in node.EnumerateObject()) { if (!names.Add(item.Name)) throw Invalid("Duplicate JSON property."); Unique(item.Value); } }
        else if (node.ValueKind == JsonValueKind.Array) foreach (var item in node.EnumerateArray()) Unique(item);
    }
    private static void Fields(JsonObject node, params string[] allowed)
    { if (node.Any(field => !allowed.Contains(field.Key, StringComparer.Ordinal))) throw Invalid("Unknown fixture field; no executable options, URLs, headers or hooks are supported."); }
    private static string Text(JsonObject node, string field)
    { var text = node[field]?.GetValue<string>(); return !string.IsNullOrWhiteSpace(text) && text == text.Trim() && !text.Any(char.IsControl) ? text : throw Invalid("Required bounded fixture text: " + field); }
    private static InvalidDataException Invalid(string message) => new("Invalid public-read JSON fixture: " + message);
}

internal sealed record WorkshopPublicReadCall(string OperationId, string ContractVersion, Guid? ProjectId, JsonObject Arguments,
    string RelativeUri, int Count, int StatusCode, JsonNode Response);
