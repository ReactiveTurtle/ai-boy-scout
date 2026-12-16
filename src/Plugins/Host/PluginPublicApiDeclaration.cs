using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

// A bounded declaration and primitive URI binder, deliberately NOT a JSON Schema engine.
internal static class PluginPublicApiDeclaration
{
    internal const int ManifestBytes = 65536;
    internal const int ArgumentsBytes = 16384;
    internal const int ResponseBytes = 1048576;
    internal const int LargeReadBytes = 6 * ResponseBytes;
    internal const int CommandBytes = 65536;
    internal const int CommandDepth = 16;
    internal const int DeadlineSeconds = 15;
    private static readonly Regex Identifier = new("^[a-z][a-zA-Z0-9.-]{0,79}$", RegexOptions.CultureInvariant);
    private static readonly Regex Parameter = new("^[a-zA-Z][a-zA-Z0-9]{0,63}$", RegexOptions.CultureInvariant);

    internal static bool RequiresCommandAdmission(PluginManifest manifest, HttpRequest request)
    {
        if (request.Method != "POST" || manifest.Api is null || !request.Path.StartsWithSegments("/api/plugins/" + manifest.Id, out var path)) return false;
        foreach (var operation in manifest.Api["operations"]!.AsArray())
            if (operation!["requestSchema"] is not null &&
                new TemplateMatcher(TemplateParser.Parse(operation["path"]!.GetValue<string>()), new RouteValueDictionary()).TryMatch(path, new RouteValueDictionary()))
                return true;
        return false;
    }

    internal static void ValidateManifest(string json)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(json) > ManifestBytes) throw Invalid("Manifest exceeds 64 KiB.");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 24 });
        Unique(document.RootElement);
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Any(property => property.Name != "api" && property.Name.Equals("api", StringComparison.OrdinalIgnoreCase))) throw Invalid("Use the exact api field name.");
        PluginUiSlots.ValidateContributions(document.RootElement);
        ApplicationLaunchPresentationContracts.ValidateJson(document.RootElement);
        PluginReleaseMetadata.Validate(document.RootElement);
        foreach (var property in document.RootElement.EnumerateObject().Where(property => property.Name.Equals("icon", StringComparison.OrdinalIgnoreCase)))
            if (property.Name != "icon" || property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { } icon || !Regex.IsMatch(icon, "\\A[a-z][a-z0-9_]{0,63}\\z", RegexOptions.CultureInvariant))
                throw Invalid("icon must be a lowercase local Material Symbols name up to 64 characters, not a URL or HTML.");
        if (!document.RootElement.TryGetProperty("api", out var api)) { ApplicationLaunchCommandContracts.ValidateJson(document.RootElement); return; }
        Fields(api, ["contractVersion", "description", "operations"]);
        if (!Version.TryParse(Text(api, "contractVersion", 32), out _)) throw Invalid("api.contractVersion must be an explicit numeric version (for example 1.0).");
        Text(api, "description", 4000);
        var operations = Array(api, "operations", 64);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var routes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in operations.EnumerateArray())
        {
            Fields(operation, ["id", "description", "method", "path", "context", "readOnly", "parameters", "requestSchema", "responseSchema", "permissions", "largeRead", "hostAdmission"]);
            var id = Text(operation, "id", 80);
            if (!Identifier.IsMatch(id) || !ids.Add(id)) throw Invalid("Invalid or duplicate operation id.");
            Text(operation, "description", 4000);
            var method = Text(operation, "method", 8);
            if (method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD")) throw Invalid("Unsupported API method.");
            var path = Text(operation, "path", 1024);
            if (!routes.Add(method + " " + path)) throw Invalid("Duplicate operation route.");
            var placeholders = PathParameters(path);
            var context = Text(operation, "context", 16);
            if (context is not ("global" or "project" or "worktree") ||
                (context != "global") != placeholders.Contains("projectId")) throw Invalid("Project/worktree context requires a projectId path parameter; global context cannot contain one.");
            if (!operation.TryGetProperty("readOnly", out var readOnly) || readOnly.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid("readOnly must be explicit boolean.");
            if (operation.TryGetProperty("largeRead", out var large) && (large.ValueKind != JsonValueKind.True || method != "GET" || !readOnly.GetBoolean() || context == "global"))
                throw Invalid("largeRead:true requires a read-only project or worktree GET.");
            var parameters = Array(operation, "parameters", 32);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var bound = new HashSet<string>(StringComparer.Ordinal);
            if (context != "global") bound.Add("projectId"); // Host context is implicit; an explicit matching declaration is optional.
            foreach (var parameter in parameters.EnumerateArray())
            {
                Fields(parameter, ["name", "location", "required", "schema"]);
                var name = Text(parameter, "name", 64);
                if (!Parameter.IsMatch(name) || !names.Add(name)) throw Invalid("Invalid or duplicate parameter name.");
                var location = Text(parameter, "location", 8);
                if (location is not ("path" or "query")) throw Invalid("Only path/query parameters are supported, never headers or arbitrary URLs.");
                if (!parameter.TryGetProperty("required", out var required) || required.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid("Parameter required must be boolean.");
                if (location == "path" && (!required.GetBoolean() || !placeholders.Contains(name) || !bound.Add(name) && name != "projectId")) throw Invalid("Path parameter must be required and match its placeholder.");
                if (location == "query" && placeholders.Contains(name)) throw Invalid("Path placeholder cannot be supplied as a query parameter.");
                Schema(parameter.GetProperty("schema"));
                if (parameter.GetProperty("schema").GetProperty("type").GetString() is not ("string" or "integer" or "number" or "boolean")) throw Invalid("URI parameters support primitive schemas only.");
                if (name == "projectId" && (location != "path" || parameter.GetProperty("schema").GetProperty("type").GetString() != "string")) throw Invalid("projectId must be a required string path parameter supplied by host context.");
            }
            if (!bound.SetEquals(placeholders)) throw Invalid("Every path placeholder requires exactly one declaration.");
            if (context == "worktree" && !names.Contains("directory")) throw Invalid("Worktree API requires a directory parameter.");
            Schema(operation.GetProperty("responseSchema"));
            if (operation.TryGetProperty("requestSchema", out var requestSchema))
            {
                Schema(requestSchema);
                if (method != "POST" || readOnly.GetBoolean() || context == "global" || requestSchema.GetProperty("type").GetString() != "object" ||
                    !requestSchema.TryGetProperty("properties", out var properties) || !properties.TryGetProperty("requestId", out var requestId) ||
                    requestId.GetProperty("type").GetString() != "string" || !requestId.TryGetProperty("format", out var format) || format.GetString() != "uuid" ||
                    !requestSchema.TryGetProperty("required", out var required) || !required.EnumerateArray().Any(item => item.GetString() == "requestId"))
                    throw Invalid("Command requestSchema requires a project/worktree POST with readOnly=false and required string requestId (format uuid).");
            }
            if (operation.TryGetProperty("hostAdmission", out var admission))
            {
                if (admission.ValueKind != JsonValueKind.String || admission.GetString() != "application-command-v1" ||
                    method != "POST" || readOnly.GetBoolean() || context != "project" || requestSchema.ValueKind != JsonValueKind.Object)
                    throw Invalid("hostAdmission requires application-command-v1 on a controlled project POST.");
                var properties = requestSchema.GetProperty("properties");
                var required = requestSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()).ToHashSet(StringComparer.Ordinal);
                foreach (var (name, type) in new[] { ("directory", "string"), ("expectedProfileVersion", "string"), ("expectedBindingRevision", "integer") })
                    if (!required.Contains(name) || !properties.TryGetProperty(name, out var property) || property.GetProperty("type").GetString() != type)
                        throw Invalid("Application admission requires directory/profile/binding fields with explicit types.");
            }
            var permissions = Array(operation, "permissions", 16); var permissionIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var permission in permissions.EnumerateArray())
                if (permission.ValueKind != JsonValueKind.String || permission.GetString() is not { Length: > 0 and <= 128 } permissionId ||
                    !Identifier.IsMatch(permissionId) || !permissionIds.Add(permissionId)) throw Invalid("Invalid or duplicate permission id.");
        }
        ApplicationLaunchCommandContracts.ValidateJson(document.RootElement);
    }

    // Schemas are useful descriptions using this exact subset, not executable validators.
    // Parameter binding enforces type only; response schemas are documentation, not a success claim.
    private static void Schema(JsonElement schema, int depth = 0)
    {
        if (depth > 8) throw Invalid("Schema nesting exceeds 8.");
        Fields(schema, ["type", "description", "properties", "required", "items", "enum", "format", "additionalProperties"]);
        var type = Text(schema, "type", 16);
        if (type is not ("object" or "array" or "string" or "integer" or "number" or "boolean" or "null")) throw Invalid("Unsupported schema type.");
        if (schema.TryGetProperty("description", out _)) Text(schema, "description", 4000);
        if (schema.TryGetProperty("format", out _)) Text(schema, "format", 80);
        if (schema.TryGetProperty("properties", out var properties))
        {
            if (type != "object" || properties.ValueKind != JsonValueKind.Object || properties.EnumerateObject().Count() > 64) throw Invalid("Invalid schema properties.");
            foreach (var property in properties.EnumerateObject())
            { if (property.Name.Length is 0 or > 128 || property.Name.Any(char.IsControl)) throw Invalid("Invalid schema property name."); Schema(property.Value, depth + 1); }
        }
        if (schema.TryGetProperty("required", out _))
        {
            if (type != "object") throw Invalid("required belongs to object schema.");
            var required = Array(schema, "required", 64); var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in required.EnumerateArray())
                if (name.ValueKind != JsonValueKind.String || !names.Add(name.GetString()!) || properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty(name.GetString()!, out _)) throw Invalid("Invalid required schema property.");
        }
        if (schema.TryGetProperty("items", out var items)) { if (type != "array") throw Invalid("items belongs to array schema."); Schema(items, depth + 1); }
        if (type == "array" && !schema.TryGetProperty("items", out _)) throw Invalid("Array schema requires items.");
        if (schema.TryGetProperty("additionalProperties", out var additional) && (type != "object" || additional.ValueKind is not (JsonValueKind.True or JsonValueKind.False))) throw Invalid("additionalProperties must be boolean on object schema.");
        if (schema.TryGetProperty("enum", out _))
        {
            var values = Array(schema, "enum", 64); var seen = new HashSet<string>(StringComparer.Ordinal);
            if (values.GetArrayLength() == 0) throw Invalid("Empty schema enum.");
            foreach (var value in values.EnumerateArray())
                if (!Matches(value, type) || value.ValueKind is JsonValueKind.Object or JsonValueKind.Array || !seen.Add(value.GetRawText())) throw Invalid("Invalid schema enum.");
        }
    }

    internal static JsonObject SnapshotArguments(JsonObject arguments)
    {
        if (arguments.Count > 32) throw new ArgumentException("Too many public API arguments.");
        var snapshot = new JsonObject(); var bytes = 2;
        // Accept JSON DOM primitives only. Never serialize a JsonValue holding a private CLR object.
        foreach (var argument in arguments)
        {
            if (argument.Value is not JsonValue value || !value.TryGetValue<JsonElement>(out var element))
            {
                if (argument.Value is not JsonValue primitive) throw new ArgumentException("API arguments must be JSON primitives.");
                string literal;
                if (primitive.TryGetValue<string>(out var text)) literal = JsonSerializer.Serialize(text);
                else if (primitive.TryGetValue<bool>(out var boolean)) literal = boolean ? "true" : "false";
                else if (primitive.TryGetValue<int>(out var integer)) literal = integer.ToString(System.Globalization.CultureInfo.InvariantCulture);
                else if (primitive.TryGetValue<long>(out var number)) literal = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                else if (primitive.TryGetValue<double>(out var real) && double.IsFinite(real)) literal = real.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                else throw new ArgumentException("API arguments must be JSON primitives.");
                using var document = JsonDocument.Parse(literal); element = document.RootElement.Clone();
            }
            if (element.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Null or JsonValueKind.Undefined) throw new ArgumentException("API arguments must be non-null primitives.");
            bytes = checked(bytes + System.Text.Encoding.UTF8.GetByteCount(argument.Key) + System.Text.Encoding.UTF8.GetByteCount(element.GetRawText()) + 4);
            if (bytes > ArgumentsBytes) throw new ArgumentException("Public API arguments exceed 16 KiB.");
            snapshot.Add(argument.Key, JsonValue.Create(element.Clone()));
        }
        return snapshot;
    }
    internal static string Bind(JsonObject operation, Guid? projectId, JsonObject arguments)
    {
        var supplied = arguments.ToDictionary(item => item.Key, item => item.Value!.GetValue<JsonElement>(), StringComparer.Ordinal);
        if (supplied.ContainsKey("projectId")) throw new ArgumentException("projectId is supplied only by host context, not arguments.");
        var path = operation["path"]!.GetValue<string>(); var query = new List<string>();
        if (projectId is { } project) path = path.Replace("{projectId}", project.ToString(), StringComparison.Ordinal);
        foreach (var parameter in operation["parameters"]!.AsArray().Select(node => node!.AsObject()))
        {
            var name = parameter["name"]!.GetValue<string>(); var location = parameter["location"]!.GetValue<string>();
            JsonElement value;
            if (name == "projectId")
            {
                if (projectId is null || supplied.ContainsKey(name)) throw new ArgumentException("projectId is supplied only by host context, not arguments.");
                value = JsonSerializer.SerializeToElement(projectId.Value.ToString());
            }
            else if (!supplied.Remove(name, out value))
            { if (parameter["required"]!.GetValue<bool>()) throw new ArgumentException("Missing API argument: " + name); else continue; }
            if (!Matches(value, parameter["schema"]!["type"]!.GetValue<string>())) throw new ArgumentException("Incorrect primitive type for API argument: " + name);
            var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            if (text.Length > 4096 || text.Any(char.IsControl) || location == "path" && (text.Length == 0 || text is "." or ".." || text.IndexOfAny(['/', '\\', '%', ':', '?', '#']) >= 0)) throw new ArgumentException("Unsafe API argument: " + name);
            if (location == "path") path = path.Replace("{" + name + "}", Uri.EscapeDataString(text), StringComparison.Ordinal);
            else query.Add(Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(text));
        }
        if (supplied.Count != 0) throw new ArgumentException("Undeclared API argument: " + supplied.Keys.First());
        return path + (query.Count == 0 ? "" : "?" + string.Join("&", query));
    }

    private static bool Matches(JsonElement value, string type) => type switch
    { "string" => value.ValueKind == JsonValueKind.String, "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
      "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _), "number" => value.ValueKind == JsonValueKind.Number,
      "object" => value.ValueKind == JsonValueKind.Object, "array" => value.ValueKind == JsonValueKind.Array, "null" => value.ValueKind == JsonValueKind.Null, _ => false };
    private static HashSet<string> PathParameters(string path)
    {
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.Length == 1 || path.IndexOfAny(['\\', '%', ':', '?', '#']) >= 0 || path.Any(char.IsControl)) throw Invalid("API path must be a package-relative absolute route, not a URL.");
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in path[1..].Split('/'))
        {
            if (part.StartsWith('{') && part.EndsWith('}'))
            { var name = part[1..^1]; if (!Parameter.IsMatch(name) || !result.Add(name)) throw Invalid("Invalid or duplicate path placeholder."); }
            else if (!Regex.IsMatch(part, "^[a-zA-Z0-9_-][a-zA-Z0-9._-]*$", RegexOptions.CultureInvariant) || part is "." or "..") throw Invalid("Invalid API path segment.");
        }
        return result;
    }
    private static JsonElement Array(JsonElement node, string field, int maximum)
    { if (!node.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > maximum) throw Invalid("Invalid/bounded array: " + field); return value; }
    private static string Text(JsonElement node, string field, int maximum)
    { if (!node.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text || text.Length > maximum || text != text.Trim() || text.Any(char.IsControl)) throw Invalid("Invalid text: " + field); return text; }
    private static void Fields(JsonElement node, string[] allowed)
    { if (node.ValueKind != JsonValueKind.Object || node.EnumerateObject().Any(property => !allowed.Contains(property.Name, StringComparer.Ordinal))) throw Invalid("Unknown/malformed public API declaration field."); }
    private static void Unique(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        { var seen = new HashSet<string>(StringComparer.Ordinal); foreach (var property in node.EnumerateObject()) { if (!seen.Add(property.Name)) throw Invalid("Duplicate JSON property: " + property.Name); Unique(property.Value); } }
        else if (node.ValueKind == JsonValueKind.Array) foreach (var item in node.EnumerateArray()) Unique(item);
    }
    private static InvalidDataException Invalid(string message) => new("Invalid plugin public API declaration: " + message);
}
