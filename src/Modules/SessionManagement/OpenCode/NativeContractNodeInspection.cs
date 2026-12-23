using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;

namespace SessionManagement.OpenCode;

// Diagnostic projection of SIX known roots, not a JSON Schema evaluator/resolver.
// Never follows references or alters the predicates which govern WorkTurn/G1.
internal static class NativeContractNodeInspection
{
    private const string ParametersPath = "/api/session/{sessionID}/message/get/parameters";
    private const int MaximumBytes = 8192;
    internal static bool Allowed(string path) => path is ParametersPath or
        "/api/session/{sessionID}/prompt/requestBody/schema" or
        "/components/schemas/Session.Message.Assistant" or
        "/components/schemas/Prompt.AgentAttachment" or
        "/components/schemas/Session.Message.Compaction.Completed" or
        "/components/schemas/Session.Message.ToolState.Running";

    internal static ExternalContractNodeInspection Create(string path, JsonNode? expected, JsonNode? actual)
    {
        if (!Allowed(path)) throw new ArgumentException("Unknown diagnostic root.", nameof(path));
        ExternalContractNodeInspection Unavailable(string code) => new(path, "Incomplete", code, "Unknown", null, null, 0);
        if (expected is null || actual is null) return Unavailable("NodeMissingOrNull");
        try
        {
            var projection = new Projection();
            var e = projection.Root(expected, path == ParametersPath);
            var a = projection.Root(actual, path == ParametersPath);
            var omitted = projection.Omitted;
            var result = new ExternalContractNodeInspection(path, omitted == 0 ? "Complete" : "Incomplete",
                omitted == 0 ? "Projected" : "FieldsOmitted", omitted != 0 ? "Unknown" :
                    JsonNode.DeepEquals(e, a) ? "Equal" : JsonNode.DeepEquals(WithoutAnnotations(e), WithoutAnnotations(a)) ? "AnnotationsOnly" : "Structure",
                JsonSerializer.SerializeToElement(e), JsonSerializer.SerializeToElement(a), omitted);
            return JsonSerializer.SerializeToUtf8Bytes(result).Length <= MaximumBytes ? result : Unavailable("NodeLimitExceeded");
        }
        catch (ProjectionLimitException) { return Unavailable("NodeLimitExceeded"); }
        catch (ProjectionShapeException) { return Unavailable("NodeShapeUnknown"); }
    }

    // Independent owner check: no provider can use the additive DTO to export an
    // arbitrary path, unknown schema keyword, external reference or unbounded subtree.
    internal static bool Valid(ExternalContractNodeDetails? details, IReadOnlyList<ExternalContractMismatch> mismatches)
    {
        if (details is null) return true; // Older source: detail is unavailable, not known empty.
        if (details.Nodes is not { Count: <= 6 } nodes || nodes.Any(node => node is null || !Allowed(node.Path)) ||
            nodes.Select(node => node.Path).Distinct(StringComparer.Ordinal).Count() != nodes.Count ||
            !nodes.Select(node => node.Path).ToHashSet(StringComparer.Ordinal).SetEquals(mismatches.Where(m => Allowed(m.Path)).Select(m => m.Path))) return false;
        foreach (var node in nodes)
        {
            if (node.OmittedFields is < 0 or > 512 || JsonSerializer.SerializeToUtf8Bytes(node).Length > MaximumBytes) return false;
            if (node.Expected is null && node.Actual is null)
            {
                if (node.Coverage != "Incomplete" || node.DifferenceKind != "Unknown" || node.OmittedFields != 0 ||
                    node.Code is not ("NodeLimitExceeded" or "NodeShapeUnknown" or "NodeMissingOrNull")) return false;
                continue;
            }
            if (node.Expected is not { } expected || node.Actual is not { } actual) return false;
            var rebuilt = Create(node.Path, JsonNode.Parse(expected.GetRawText()), JsonNode.Parse(actual.GetRawText()));
            if (rebuilt.Coverage != "Complete" || !JsonElement.DeepEquals(expected, rebuilt.Expected!.Value) || !JsonElement.DeepEquals(actual, rebuilt.Actual!.Value)) return false;
            if (node.OmittedFields == 0)
            {
                if (node.Coverage != "Complete" || node.Code != "Projected" || node.DifferenceKind != rebuilt.DifferenceKind) return false;
            }
            else if (node.Coverage != "Incomplete" || node.Code != "FieldsOmitted" || node.DifferenceKind != "Unknown") return false;
        }
        return true;
    }

    private static JsonNode WithoutAnnotations(JsonNode value)
    {
        // Only annotation positions, never protocol properties named description/title.
        JsonNode Walk(JsonNode node, bool map = false)
        {
            if (node is JsonArray array) return new JsonArray(array.Select(v => v is null ? null : Walk(v)).ToArray());
            if (node is not JsonObject obj) return node.DeepClone();
            var result = new JsonObject();
            foreach (var p in obj)
            {
                if (!map && p.Key is "description" or "title") continue;
                result[p.Key] = p.Value is null ? null : Walk(p.Value, !map && p.Key == "properties");
            }
            return result;
        }
        return Walk(value);
    }

    private sealed class ProjectionLimitException : Exception;
    private sealed class ProjectionShapeException : Exception;
    private sealed class Projection
    {
        private int visits;
        internal int Omitted { get; private set; }
        private void Visit(int depth)
        { if (++visits > 512 || depth > 16) throw new ProjectionLimitException(); }
        private static void Count(int count) { if (count > 64) throw new ProjectionLimitException(); }
        private static JsonNode String(JsonNode? value, int maximum = 1024)
        {
            if (value is not JsonValue scalar || !scalar.TryGetValue<string>(out var text)) throw new ProjectionShapeException();
            if (text.Length > maximum) throw new ProjectionLimitException();
            return JsonValue.Create(text)!;
        }
        private static JsonNode Scalar(JsonNode? value)
        {
            if (value is not JsonValue) throw new ProjectionShapeException();
            if (value.GetValueKind() == JsonValueKind.String) return String(value);
            if (value.GetValueKind() is not (JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)) throw new ProjectionShapeException();
            if (value.ToJsonString().Length > 128) throw new ProjectionLimitException();
            return value.DeepClone();
        }
        internal JsonNode Root(JsonNode node, bool parameters) => parameters ? Array(node, 0, (v, d) => Parameter(v, d)) : Schema(node, 0);
        private JsonNode Array(JsonNode? value, int depth, Func<JsonNode?, int, JsonNode?> project)
        {
            Visit(depth); if (value is not JsonArray array) throw new ProjectionShapeException(); Count(array.Count);
            return new JsonArray(array.Select(v => project(v, depth + 1)).ToArray());
        }
        private JsonNode Parameter(JsonNode? value, int depth)
        {
            Visit(depth); if (value is not JsonObject obj) throw new ProjectionShapeException(); Count(obj.Count);
            var result = new JsonObject();
            foreach (var p in obj)
            {
                Visit(depth + 1);
                switch (p.Key)
                {
                    case "schema": result[p.Key] = Schema(p.Value, depth + 1); break;
                    case "name": case "in": case "style": result[p.Key] = String(p.Value, 128); break;
                    case "description": result[p.Key] = String(p.Value); break;
                    case "required": case "deprecated": case "allowEmptyValue": case "explode": case "allowReserved":
                        if (p.Value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) throw new ProjectionShapeException();
                        result[p.Key] = p.Value.DeepClone(); break;
                    default: Omitted++; break;
                }
            }
            return result;
        }
        private JsonNode Schema(JsonNode? value, int depth)
        {
            Visit(depth);
            if (value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return value.DeepClone();
            if (value is not JsonObject obj) throw new ProjectionShapeException(); Count(obj.Count);
            var result = new JsonObject();
            foreach (var p in obj)
            {
                Visit(depth + 1);
                switch (p.Key)
                {
                    case "$ref":
                        var reference = String(p.Value, 256).GetValue<string>();
                        const string prefix = "#/components/schemas/";
                        if (!reference.StartsWith(prefix, StringComparison.Ordinal) || reference.Length == prefix.Length ||
                            reference[prefix.Length..].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))) { Omitted++; break; }
                        result[p.Key] = JsonValue.Create(reference); break;
                    case "properties":
                        if (p.Value is not JsonObject properties) throw new ProjectionShapeException(); Count(properties.Count);
                        Visit(depth + 1); var map = new JsonObject();
                        foreach (var property in properties)
                        {
                            if (property.Key.Length > 128) throw new ProjectionLimitException();
                            map[property.Key] = Schema(property.Value, depth + 2);
                        }
                        result[p.Key] = map; break;
                    case "items": case "additionalProperties": case "not": case "contains": case "if": case "then": case "else":
                        result[p.Key] = Schema(p.Value, depth + 1); break;
                    case "anyOf": case "oneOf": case "allOf": case "prefixItems":
                        result[p.Key] = Array(p.Value, depth + 1, Schema); break;
                    case "required":
                        result[p.Key] = Array(p.Value, depth + 1, (v, d) => { Visit(d); return String(v, 128); }); break;
                    case "enum":
                        result[p.Key] = Array(p.Value, depth + 1, (v, d) => { Visit(d); return v is null ? null : Scalar(v); }); break;
                    case "const": result[p.Key] = p.Value is null ? null : Scalar(p.Value); break;
                    case "type":
                        result[p.Key] = p.Value is JsonArray ? Array(p.Value, depth + 1, (v, d) => { Visit(d); return String(v, 128); }) : String(p.Value, 128); break;
                    case "description": case "title": case "format": case "pattern": case "contentEncoding": case "contentMediaType":
                        result[p.Key] = String(p.Value); break;
                    case "minimum": case "maximum": case "exclusiveMinimum": case "exclusiveMaximum": case "multipleOf":
                    case "minLength": case "maxLength": case "minItems": case "maxItems": case "minProperties": case "maxProperties": case "minContains": case "maxContains":
                        if (p.Value?.GetValueKind() != JsonValueKind.Number) throw new ProjectionShapeException();
                        result[p.Key] = Scalar(p.Value); break;
                    case "uniqueItems": case "deprecated": case "readOnly": case "writeOnly":
                        if (p.Value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) throw new ProjectionShapeException();
                        result[p.Key] = p.Value.DeepClone(); break;
                    // examples/defaults/vendor fields and every unknown keyword are NOT exported.
                    default: Omitted++; break;
                }
            }
            return result;
        }
    }
}
