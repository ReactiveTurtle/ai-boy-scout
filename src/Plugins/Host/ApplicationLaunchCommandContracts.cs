using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

// Bounded inert metadata. Validate before executing DLLs; operation references never grant a caller.
internal static class ApplicationLaunchCommandContracts
{
    internal static void ValidateJson(JsonElement root)
    {
        foreach (var field in root.EnumerateObject().Where(field => field.Name.Equals("launchCommands", StringComparison.OrdinalIgnoreCase)))
        {
            if (field.Name != "launchCommands") throw Invalid("Use exact launchCommands spelling.");
            Fields(field.Value, ["contract", "apiContractVersion", "resultContract", "start", "stop", "status", "observations", "actions"]);
            foreach (var name in new[] { "contract", "apiContractVersion", "resultContract", "start", "stop", "status", "observations" }) Text(field.Value, name, 80);
            if (field.Value.TryGetProperty("actions", out var actions))
            {
                if (actions.ValueKind != JsonValueKind.Array || actions.GetArrayLength() > 32) throw Invalid("At most32 command actions.");
                foreach (var action in actions.EnumerateArray())
                {
                    Fields(action, ["id", "component", "title", "description", "contract", "command", "status"]);
                    foreach (var name in new[] { "id", "component", "title", "contract", "command", "status" }) Text(action, name, 80);
                    Text(action, "description", 4000);
                }
            }
        }
        if (!root.TryGetProperty("launchCommands", out _)) return;
        var manifest = root.Deserialize<PluginManifest>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _ = Snapshot(manifest ?? throw Invalid("Missing manifest."));
    }

    internal static ApplicationLaunchCommands? Snapshot(PluginManifest manifest)
    {
        if (manifest.LaunchCommands is not { } commands) return null;
        if (commands.Contract != ApplicationLaunchCommands.ContractId || manifest.RuntimeMode != "isolated-v1" || string.IsNullOrWhiteSpace(manifest.Assembly) ||
            manifest.Exports.Any(value => value is "application-launch-engine" or "application-launch-provider") ||
            !manifest.Exports.Contains(IPluginWorktreeMutationGuard.ContractId, StringComparer.Ordinal) ||
            manifest.LaunchPresentation is not { Count: > 0 and <= 32 } || manifest.Api is null ||
            commands.ApiContractVersion != manifest.Api["contractVersion"]?.GetValue<string>() || !Version.TryParse(commands.ApiContractVersion, out _) ||
            !Id(commands.ResultContract) || commands.Actions is null || commands.Actions.Count > 32)
            throw Invalid("Command mode requires isolated backend, owner guard, presentation and matching API version; managed engine/provider exports cannot be mixed.");
        var used = new HashSet<string>(StringComparer.Ordinal);
        JsonObject Operation(string id, bool command)
        {
            if (!Id(id) || !used.Add(id)) throw Invalid("Operation references must be unique declared IDs.");
            var operation = manifest.Api["operations"]!.AsArray().Select(value => value!.AsObject()).SingleOrDefault(value => value["id"]?.GetValue<string>() == id)
                ?? throw Invalid("Undeclared operation reference: " + id);
            if (operation["permissions"]?.AsArray().Count != 0 || operation["method"]?.GetValue<string>() != (command ? "POST" : "GET") ||
                operation["readOnly"]?.GetValue<bool>() != !command || operation["context"]?.GetValue<string>() != (command ? "project" : "worktree") ||
                command && operation["hostAdmission"]?.GetValue<string>() != "application-command-v1")
                throw Invalid("Commands require admitted project POST; reads require worktree GET, without unsupported permissions.");
            return operation;
        }
        void RequiredBody(JsonObject operation, string name, string type, string? format = null)
        {
            var schema = operation["requestSchema"];
            if (schema?["properties"]?[name]?["type"]?.GetValue<string>() != type || schema["required"] is not JsonArray required ||
                !required.Any(value => value?.GetValue<string>() == name) || format is not null && schema["properties"]![name]!["format"]?.GetValue<string>() != format)
                throw Invalid("Command requires typed field: " + name);
        }
        void CommandFields(JsonObject operation)
        {
            RequiredBody(operation, "requestId", "string", "uuid"); RequiredBody(operation, "directory", "string");
            RequiredBody(operation, "component", "string"); RequiredBody(operation, "expectedProfileVersion", "string"); RequiredBody(operation, "expectedBindingRevision", "integer");
        }
        void ReadFields(JsonObject operation, params string[] names)
        {
            var parameters = operation["parameters"]!.AsArray();
            foreach (var name in names)
                if (!parameters.Any(value => value?["name"]?.GetValue<string>() == name && value["location"]?.GetValue<string>() == "query" &&
                    value["required"]?.GetValue<bool>() == true && value["schema"]?["type"]?.GetValue<string>() == "string"))
                    throw Invalid("Read requires string query parameter: " + name);
            if (parameters.Any(value => value?["name"]?.GetValue<string>() is { } name && name != "projectId" && !names.Contains(name, StringComparer.Ordinal)))
                throw Invalid("Undeclared consumer binding for read parameters.");
        }
        CommandFields(Operation(commands.Start, true)); CommandFields(Operation(commands.Stop, true));
        ReadFields(Operation(commands.Status, false), "directory", "component", "runId");
        ReadFields(Operation(commands.Observations, false), "directory");
        var components = ApplicationLaunchPresentationContracts.Snapshot(manifest).Select(value => value.Component).ToHashSet(StringComparer.Ordinal);
        var actions = new List<ApplicationLaunchCommandAction>(); var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in commands.Actions)
        {
            if (action is null || !Id(action.Id) || !Id(action.Contract) || !components.Contains(action.Component) ||
                !keys.Add(action.Component + "\0" + action.Id) || !Label(action.Title, 80) || !Label(action.Description, 4000))
                throw Invalid("Invalid or duplicate component action metadata.");
            CommandFields(Operation(action.Command, true)); ReadFields(Operation(action.Status, false), "directory", "component", "operationId");
            actions.Add(action with { });
        }
        return commands with { Actions = actions.AsReadOnly() };
    }

    internal static bool Same(ApplicationLaunchCommands? left, ApplicationLaunchCommands? right) =>
        JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);
    private static bool Id(string? value) => value is not null && Regex.IsMatch(value, "\\A[a-z][a-zA-Z0-9.-]{0,79}\\z", RegexOptions.CultureInvariant);
    private static bool Label(string? value, int limit) => !string.IsNullOrWhiteSpace(value) && value.Length <= limit && value == value.Trim() && !value.Any(char.IsControl);
    private static void Fields(JsonElement value, string[] allowed)
    { if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Any(field => !allowed.Contains(field.Name, StringComparer.Ordinal))) throw Invalid("Unknown or invalid command-mode metadata fields."); }
    private static void Text(JsonElement value, string name, int limit)
    { if (!value.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String || !Label(field.GetString(), limit)) throw Invalid("Missing or invalid command-mode field: " + name); }
    private static InvalidDataException Invalid(string message) => new("launchCommands: " + message);
}
