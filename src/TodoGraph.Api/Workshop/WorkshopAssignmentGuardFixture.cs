using System.Text;
using System.Text.Json.Nodes;

namespace TodoGraph.Api.Workshop;

/// <summary>Fixed data-only guard scenarios, shared by host preflight and the offline harness.
/// No paths, commands, providers, executable fixtures or actual session submissions are accepted.</summary>
internal sealed record WorkshopAssignmentGuardFixture(string Contract, IReadOnlyList<WorkshopAssignmentGuardCase> Cases)
{
    internal const string Profile = "assignment-guard-v1";
    internal const string Guide = "A dedicated assignment-guard-v1 profile is supported by plugin_verify for isolated-v1 packages exporting ONLY assignment-guard with no dependencies. Declare workshop.checks.json assignmentGuard: {profile:'assignment-guard-v1',contract:'exact stable guard contract',cases:[{beforeSubmission:false,context:{...},outcome:'Allowed'},{beforeSubmission:false,context:{...},outcome:'Rejected',error:'Unauthorized'},{beforeSubmission:true,context:{...},outcome:'Allowed'},{beforeSubmission:true,context:{...},outcome:'Rejected',error:'Unauthorized'}]}. Use 4–16 cases, at least one Allowed and Rejected per phase; error is Unauthorized, Argument, Invalid or NotFound and required ONLY for Rejected. Each context is a JSON object up to 8 KiB. Calls use a synthetic request/model and the fixed scratch project11111111-1111-1111-1111-111111111111/directory /tmp/workshop-project; the profile cannot seed business storage or submit sessions/Git actions. The actual host proxy, ownership/disabled/misaddress rejection, unchanged caller context, declared HTTP assertions and six collected generations are checked in offline Docker, retaining host proxy/tasks/errors. Other exports/dependencies or missing guard profile remain compile-only Partial/Blocked; the public-read fixture cannot be combined with this profile yet. A PASS covers these declared synthetic guard cases and lifecycle ONLY, not rebase, native handles, real sessions, installation or full business/UI E2E. Do not remove needed dependencies, guard behavior or functionality merely to pass. Old receipts/intents are not rewritten; new source needs a fresh verification UUID.";

    internal static WorkshopAssignmentGuardFixture? Load(string snapshot)
    {
        var path = Path.Combine(snapshot, "workshop.checks.json");
        if (!File.Exists(path)) return null;
        var checks = WorkshopPublicReadFixture.Read(path, 65536);
        if (!checks.TryGetPropertyValue("assignmentGuard", out var declaration)) return null;
        var guard = declaration as JsonObject ?? throw Invalid("assignmentGuard must be an object.");
        Fields(guard, "profile", "contract", "cases");
        if (guard["profile"]?.GetValue<string>() != Profile) throw new NotSupportedException("Unsupported assignment guard fixture profile; native/process or arbitrary executable profiles are not covered.");
        if (checks["publicApis"] is JsonArray profiles && profiles.Count != 0)
            throw new NotSupportedException("Unsupported assignment guard fixture combination with publicApis; a combined capability fixture is required.");
        var manifest = WorkshopPublicReadFixture.Read(Path.Combine(snapshot, "plugin.json"), 65536);
        if (manifest["runtimeMode"]?.GetValue<string>() != "isolated-v1" || manifest["assembly"] is not JsonValue ||
            manifest["exports"] is not JsonArray exports || !exports.Any(item => item?.GetValue<string>() == "assignment-guard"))
            throw Invalid("The profile requires an isolated-v1 backend declaring assignment-guard.");
        var contract = guard["contract"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(contract) || Encoding.UTF8.GetByteCount(contract) > 65536) throw Invalid("Explicit nonempty guard contract up to 64 KiB is required.");
        if (guard["cases"] is not JsonArray cases || cases.Count is < 4 or > 16) throw Invalid("Declare 4–16 guard cases covering both phases with Allowed and Rejected outcomes.");
        var result = new List<WorkshopAssignmentGuardCase>();
        foreach (var item in cases)
        {
            var scenario = item as JsonObject ?? throw Invalid("Guard case must be an object.");
            Fields(scenario, "beforeSubmission", "context", "outcome", "error");
            if (scenario["beforeSubmission"] is not JsonValue phase || !phase.TryGetValue<bool>(out var before)) throw Invalid("Explicit boolean beforeSubmission required.");
            var context = scenario["context"] as JsonObject ?? throw Invalid("Explicit JSON object context required.");
            if (Encoding.UTF8.GetByteCount(context.ToJsonString()) > 8192) throw Invalid("Each guard context is bounded to 8 KiB.");
            var nodes = 0; Budget(context, 0, ref nodes);
            var outcome = scenario["outcome"]?.GetValue<string>(); var error = scenario["error"]?.GetValue<string>();
            if (outcome is not ("Allowed" or "Rejected") || outcome == "Allowed" && scenario.ContainsKey("error") ||
                outcome == "Rejected" && error is not ("Unauthorized" or "Argument" or "Invalid" or "NotFound"))
                throw Invalid("Allowed has no error; Rejected requires Unauthorized, Argument, Invalid or NotFound. Cancellation/IO/runtime failures are not guard rejection evidence.");
            result.Add(new(before, (JsonObject)context.DeepClone(), outcome, error));
        }
        foreach (var before in new[] { false, true })
            if (!result.Any(item => item.BeforeSubmission == before && item.Outcome == "Allowed") || !result.Any(item => item.BeforeSubmission == before && item.Outcome == "Rejected"))
                throw Invalid("Cover both phases with at least one Allowed and Rejected case each.");
        return new(contract, result);
    }
    private static void Fields(JsonObject node, params string[] allowed)
    { if (node.Any(item => !allowed.Contains(item.Key, StringComparer.Ordinal))) throw Invalid("Unknown assignment guard fixture field; commands, paths, URLs, hooks and setup code are forbidden."); }
    private static void Budget(JsonNode? node, int depth, ref int nodes)
    {
        if (++nodes > 512 || depth > 12) throw Invalid("Guard context exceeds 512 nodes or depth12.");
        if (node is JsonObject obj) foreach (var item in obj) Budget(item.Value, depth + 1, ref nodes);
        else if (node is JsonArray array) foreach (var item in array) Budget(item, depth + 1, ref nodes);
    }
    private static InvalidDataException Invalid(string message) => new("Invalid assignment guard fixture: " + message);
}

internal sealed record WorkshopAssignmentGuardCase(bool BeforeSubmission, JsonObject Context, string Outcome, string? Error);
