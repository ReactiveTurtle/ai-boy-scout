using System.Text.Json.Nodes;

namespace SessionManagement.OpenCode;

internal enum NativeContractVariant { Public, OpenCode227, OpenCode267, Unknown }

// Immutable SOURCE profiles, never learned from a live schema/report. The versioned
// variants contain only fixed differences observed through the authorized owner inspector.
// No annotation stripping, optional-field wildcard or generic reference resolution.
internal static class NativeContractProfiles
{
    internal const string PublicInbox = "List user, synthetic, compaction and move items not yet delivered to the agent, oldest first. Delivered user and synthetic items move to session.message.list.";
    private const string Inbox227 = "List durable enqueued session work not yet delivered, ordered by enqueue sequence. Includes user, synthetic, compaction, and move items.";
    private const string Messages227 = "Retrieve projected messages for a session, optionally filtered by type. Items keep the requested order across pages; use cursor.next or cursor.previous to move through the ordered timeline, passing the same type filter on each page.";
    private static readonly JsonObject publicTerminal = JsonNode.Parse(NativeWorkTurnFacts.KnownProfile)!.AsObject();
    private static readonly JsonObject terminal227 = CreateTerminal227();
    private static readonly JsonObject terminal267 = CreateTerminal267();
    private static readonly JsonObject publicPrompt = JsonNode.Parse(NativeContinuationPlan.PromptSchema)!.AsObject();
    private static readonly JsonObject prompt227 = CreatePrompt227();
    private static readonly string[] changedDefinitions = ["Session.Message.Assistant", "Prompt.AgentAttachment", "Session.Message.Compaction.Completed", "Session.Message.ToolState.Running"];

    internal static NativeContractVariant Select(JsonObject? document, string? version)
    {
        // Preserve the established public-profile path for existing source versions.
        // Extra profiles are addressable ONLY by the verified transport's exact version.
        var variant = version switch { "2.2.7" => NativeContractVariant.OpenCode227, "2.6.7" => NativeContractVariant.OpenCode267, _ => NativeContractVariant.Public };
        if (variant == NativeContractVariant.Public) return variant;
        if (ChangedRootsMatch(document, variant)) return variant;
        if (ChangedRootsMatch(document, NativeContractVariant.Public)) return NativeContractVariant.Public;
        return NativeContractVariant.Unknown; // No per-node mixing of known snapshots.
    }
    internal static JsonObject Terminal(NativeContractVariant variant) => variant switch
    {
        NativeContractVariant.Public => publicTerminal,
        NativeContractVariant.OpenCode227 => terminal227,
        NativeContractVariant.OpenCode267 => terminal267,
        _ => throw new InvalidOperationException("Unknown native profile.")
    };
    internal static JsonObject Prompt(NativeContractVariant variant) => variant switch
    {
        NativeContractVariant.Public => publicPrompt,
        NativeContractVariant.OpenCode227 => prompt227,
        NativeContractVariant.OpenCode267 => publicPrompt,
        _ => throw new InvalidOperationException("Unknown native profile.")
    };
    internal static string Inbox(NativeContractVariant variant) => variant == NativeContractVariant.OpenCode227 ? Inbox227 : PublicInbox;

    private static bool ChangedRootsMatch(JsonObject? document, NativeContractVariant variant)
    {
        var terminal = Terminal(variant);
        return JsonNode.DeepEquals(At(document, "paths", "/api/session/{sessionID}/inbox", "get", "description"), JsonValue.Create(Inbox(variant))) &&
            JsonNode.DeepEquals(At(document, "paths", "/api/session/{sessionID}/message", "get", "description"), terminal["get"]!["description"]) &&
            JsonNode.DeepEquals(At(document, "paths", "/api/session/{sessionID}/message", "get", "parameters"), terminal["get"]!["parameters"]) &&
            changedDefinitions.All(name => JsonNode.DeepEquals(At(document, "components", "schemas", name), terminal["schemas"]![name])) &&
            JsonNode.DeepEquals(At(document, "paths", "/api/session/{sessionID}/prompt", "post", "requestBody", "content", "application/json", "schema"), Prompt(variant));
    }
    private static JsonObject CreateTerminal227()
    {
        // Transform ONLY the fixed compiled public snapshot, not any provider data.
        var result = publicTerminal.DeepClone().AsObject();
        result["get"]!["description"] = Messages227;
        foreach (var parameter in result["get"]!["parameters"]!.AsArray().OfType<JsonObject>())
        {
            if (!parameter.TryGetPropertyValue("description", out var description)) continue;
            parameter["schema"]!["description"] = description!.DeepClone(); parameter.Remove("description");
        }
        var schemas = result["schemas"]!;
        schemas["Session.Message.Assistant"]!["properties"]!.AsObject().Remove("credentialID");
        schemas["Session.Message.Assistant"]!["properties"]!["time"]!["properties"]!.AsObject().Remove("firstToken");
        schemas["Prompt.AgentAttachment"]!.AsObject().Remove("description");
        schemas["Session.Message.Compaction.Completed"]!["properties"]!.AsObject().Remove("credentialID");
        schemas["Session.Message.ToolState.Running"]!["properties"]!.AsObject().Remove("data");
        return result;
    }
    private static JsonObject CreateTerminal267()
    {
        // Exactly four query annotations move to schema; every type, required flag,
        // description value and all public definitions/body allowlists stay unchanged.
        var result = publicTerminal.DeepClone().AsObject();
        foreach (var index in new[] { 1, 2, 3, 4 })
        {
            var parameter = result["get"]!["parameters"]![index]!.AsObject();
            parameter["schema"]!["description"] = parameter["description"]!.DeepClone();
            parameter.Remove("description");
        }
        return result;
    }
    private static JsonObject CreatePrompt227()
    {
        var result = publicPrompt.DeepClone().AsObject();
        foreach (var name in new[] { "id", "metadata", "resume" }) result["properties"]![name]!.AsObject().Remove("description");
        return result;
    }
    private static JsonNode? At(JsonNode? node, params string[] path)
    { foreach (var key in path) { if (node is not JsonObject obj) return null; node = obj[key]; } return node; }
}
