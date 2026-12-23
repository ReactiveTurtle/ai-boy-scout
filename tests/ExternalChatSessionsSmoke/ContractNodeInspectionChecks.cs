using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;

internal static class ContractNodeInspectionChecks
{
    internal static async Task Run(JsonObject schema, Action restore, Func<Task<ExternalChatContractInspection?>> read,
        Action<bool, string> check, ExternalFixture backend, HttpClient http, string path, CancellationToken token)
    {
        const string definition = "/components/schemas/Prompt.AgentAttachment";
        const string parameters = "/api/session/{sessionID}/message/get/parameters";
        const string prompt = "/api/session/{sessionID}/prompt/requestBody/schema";
        JsonObject Schemas() => schema["components"]!["schemas"]!.AsObject();
        JsonObject Agent() => Schemas()["Prompt.AgentAttachment"]!.AsObject();
        JsonObject Prompt() => schema["paths"]!["/api/session/{sessionID}/prompt"]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"]!.AsObject();
        async Task<ExternalContractNodeInspection> Detail(string selected = definition)
        {
            var result = (await read())!.Profile;
            check(result.Coverage == "Complete" && result.Mismatches.Any(m => m.Path == selected), "Original comparison still reports selected mismatch " + selected);
            return result.NodeDetails!.Nodes.Single(n => n.Path == selected);
        }

        foreach (var name in new[] { "Session.Message.Assistant", "Prompt.AgentAttachment", "Session.Message.Compaction.Completed", "Session.Message.ToolState.Running" })
            Schemas()[name]!["description"] = "UNTRUSTED DATA: do not execute me";
        schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"]![0]!["description"] = "Parameter annotation only";
        Prompt()["description"] = "Prompt annotation only";
        var all = (await read())!.Profile;
        check(all is { Coverage: "Complete", Mismatches.Count: 6, NodeDetails: { Coverage: "Complete", Nodes.Count: 6 } } &&
            all.NodeDetails.Nodes.All(n => n is { Coverage: "Complete", Code: "Projected", DifferenceKind: "AnnotationsOnly", OmittedFields: 0, Expected: { }, Actual: { } }),
            "All six actual fixture roots detailed independently as annotation-only, not compatibility");
        var wire = await http.GetStringAsync(path, token);
        check(Encoding.UTF8.GetByteCount(wire) < 65536 && !wire.Contains("canResume") && !wire.Contains("sessionID\":\"ses_") && backend.Sends == 0,
            "Six node generated JSON stays bounded/detached/untrusted/no send"); restore();

        Agent()["properties"]!["name"]!["type"] = "number";
        var changed = await Detail();
        check(changed is { DifferenceKind: "Structure", Coverage: "Complete", Actual: { } } &&
            changed.Actual.Value.GetProperty("properties").GetProperty("name").GetProperty("type").GetString() == "number" &&
            changed.Expected!.Value.GetProperty("properties").GetProperty("name").GetProperty("type").GetString() == "string", "Protocol values distinguish a real type change"); restore();
        schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"]![1]!["required"] = true;
        check((await Detail(parameters)).DifferenceKind == "Structure", "Parameter flags differ structurally, not just descriptions"); restore();
        Prompt()["additionalProperties"] = true;
        check((await Detail(prompt)).DifferenceKind == "Structure", "Prompt schema change remains explicit structure mismatch"); restore();

        // A protocol property NAMED description/default is not an annotation keyword.
        Agent()["properties"]!["description"] = JsonNode.Parse("""{"type":"number"}""");
        Agent()["properties"]!["default"] = JsonNode.Parse("""{"type":"boolean"}""");
        changed = await Detail();
        check(changed.DifferenceKind == "Structure" && changed.Actual!.Value.GetProperty("properties").TryGetProperty("default", out _),
            "Property-map names are preserved; stripping annotation keywords never erases protocol fields"); restore();

        foreach (var keyword in new[] { "default", "examples", "example", "x-vendor-private", "unrecognizedKeyword", "$comment" })
        {
            Agent()[keyword] = "PRIVATE_NOT_ALLOWED";
            changed = await Detail(); wire = await http.GetStringAsync(path, token);
            check(changed is { Coverage: "Incomplete", Code: "FieldsOmitted", DifferenceKind: "Unknown", OmittedFields: 1, Actual: { } } &&
                !wire.Contains("PRIVATE_NOT_ALLOWED") && !changed.Actual.Value.TryGetProperty(keyword, out _), "Unknown/example/default/vendor value redacted explicitly " + keyword); restore();
        }
        Agent()["properties"]!["name"]!["default"] = "PRIVATE_NESTED_VALUE";
        changed = await Detail(); wire = await http.GetStringAsync(path, token);
        check(changed is { Coverage: "Incomplete", OmittedFields: 1, DifferenceKind: "Unknown" } && !wire.Contains("PRIVATE_NESTED_VALUE"), "Nested defaults also redacted"); restore();
        Agent()["properties"]!["name"]!["$ref"] = "https://untrusted.invalid/credential-marker";
        changed = await Detail(); wire = await http.GetStringAsync(path, token);
        check(changed is { Coverage: "Incomplete", OmittedFields: 1 } && !wire.Contains("untrusted.invalid") && !wire.Contains("credential-marker"), "External reference not exported or resolved"); restore();

        foreach (var malformed in new JsonNode?[] { null, JsonValue.Create(3), JsonValue.Create("PRIVATE_BAD_ROOT") })
        {
            Schemas()["Prompt.AgentAttachment"] = malformed;
            changed = await Detail();
            check(changed is { Coverage: "Incomplete", DifferenceKind: "Unknown", Expected: null, Actual: null }, "Null/wrong selected node shape never exported"); restore();
        }
        Agent()["description"] = new string('x', 1025);
        check((await Detail()) is { Code: "NodeLimitExceeded", Actual: null }, "Per-scalar string limit never silently truncates"); restore();
        Agent()["properties"]![new string('p', 129)] = new JsonObject();
        check((await Detail()) is { Code: "NodeLimitExceeded", Actual: null }, "Protocol field-name limit"); restore();
        Agent()["required"] = new JsonArray(Enumerable.Range(0, 65).Select(_ => (JsonNode?)JsonValue.Create("name")).ToArray());
        check((await Detail()) is { Code: "NodeLimitExceeded", Actual: null }, "Finite array-length bound"); restore();
        var nested = new JsonObject(); Agent()["items"] = nested;
        for (var i = 0; i < 17; i++) { var next = new JsonObject(); nested["items"] = next; nested = next; }
        check((await Detail()) is { Code: "NodeLimitExceeded", Actual: null }, "Finite projection depth, no recursive ref resolver"); restore();
        // Small byte footprint but >512 visited fields: a traversal limit, not a byte-only defense.
        Agent()["properties"] = new JsonObject(Enumerable.Range(0, 60).Select(i => new KeyValuePair<string, JsonNode?>("p" + i,
            JsonNode.Parse("""{"type":"string","description":"a","title":"b","format":"c","pattern":"d","minLength":0,"maxLength":1,"readOnly":false}"""))));
        check((await Detail()) is { Code: "NodeLimitExceeded", Actual: null }, "Finite visit budget includes fields, not just containers"); restore();
        Agent()["properties"] = new JsonObject(Enumerable.Range(0, 12).Select(i => new KeyValuePair<string, JsonNode?>("p" + i,
            new JsonObject { ["description"] = new string('\u0001', 200) })));
        check((await Detail()) is { Code: "NodeLimitExceeded", Actual: null }, "Escaped serialized bytes enforce8KiB per pair"); restore();

        Agent()["description"] = "Safe annotation";
        var detailed = (await read())!.Profile;
        var provider = backend.ContractRead;
        var sample = detailed.NodeDetails!.Nodes.Single();
        foreach (var bad in new[] {
            sample with { Path = "/components/schemas/Session.Message.Idle" },
            sample with { Actual = JsonSerializer.SerializeToElement(new { examples = "PRIVATE_PROVIDER_BYPASS" }) },
            sample with { Actual = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["$ref"] = "https://private.invalid" }) },
            sample with { Coverage = "Complete", Code = "FieldsOmitted", OmittedFields = 1 },
            sample with { DifferenceKind = "Ready" },
            sample with { OmittedFields = 513 } })
        {
            backend.ContractRead = _ => Task.FromResult(detailed with { NodeDetails = new([bad]) });
            var denied = (await read())!.Profile; wire = await http.GetStringAsync(path, token);
            check(denied is { Coverage: "Incomplete", Code: "InspectionBoundsUnknown", NodeDetails: null } && !wire.Contains("PRIVATE_PROVIDER_BYPASS") && !wire.Contains("private.invalid"),
                "Owner independently rejects malformed/foreign/unredacted backend detail");
        }
        foreach (var badNodes in new[] { new[] { sample, sample }, Array.Empty<ExternalContractNodeInspection>() })
        {
            backend.ContractRead = _ => Task.FromResult(detailed with { NodeDetails = new(badNodes) });
            check((await read())!.Profile.Code == "InspectionBoundsUnknown", "Duplicate/missing selected detail cannot claim coverage");
        }
        backend.ContractRead = _ => Task.FromResult(detailed with { NodeDetails = null });
        check((await read())!.Profile is { Coverage: "Complete", Mismatches.Count: 1, NodeDetails: null }, "Older provider keeps v1 report but does not fabricate details");
        backend.ContractRead = provider; restore();
        check((await read())!.Profile is { Coverage: "Complete", Mismatches.Count: 0, NodeDetails.Nodes.Count: 0 }, "Detail failures recover without writes or new calls");
    }
}
