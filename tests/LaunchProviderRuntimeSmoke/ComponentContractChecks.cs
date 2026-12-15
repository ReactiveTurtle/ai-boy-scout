using System.Text.Json;
using TodoGraph.Api.Applications;
using TodoGraph.Domain.Projects;

internal static class ComponentContractChecks
{
    internal static void Run()
    {
        var output = Path.GetFullPath(Path.Combine("artifacts/component-launch-contract", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(output);
        var project = Project.Create("Component profile proof", Path.Combine(output, "repository")); Directory.CreateDirectory(project.FullPath);
        var owner = project.CreateTask("Owned fixture", []); var directory = Path.Combine(output, "worktree"); Directory.CreateDirectory(directory);
        owner.SetWorktree(directory, "fixture/components");
        var store = new ApplicationProfileStore(Path.Combine(output, "legacy"));
        var old = store.Write(project, new([new("coordinator", ".", "throw 'Never execute'", [])]) { StartComponents = [new("Api", []), new("Web", ["Api"])] });
        var json = JsonSerializer.Serialize(old, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Check(!json.Contains("independentComponents", StringComparison.Ordinal), "Default false changed old profile serialization");
        Check(store.Read(project).Version == old.Version, "Old profile fingerprint changed on read");
        var profile = store.Write(project, new([new("Api", ".", "throw 'Only Api fixture'", [21381]), new("Web", ".", "throw 'Only Web fixture'", [21382])])
            { IndependentComponents = true, StartComponents = [new("Api", []), new("Web", ["Api"])] });
        var request = ApplicationLaunchProviderRequests.CaptureComponent(project, owner, directory, profile, "web", profile.Version);
        Check(request.ComponentName == "Web" && request.ServiceName == "Web" && request.SelectedComponents!.SequenceEqual(["Web"]), "Component capture expanded or misaddressed the request");
        profile.Services[1].Ports[0] = 12345;
        Check(request.Ports.SequenceEqual([21382]), "Component capture retained mutable source collections");
        Refuses(() => ApplicationLaunchProviderRequests.Capture(project, owner, directory, profile, ["Api", "Web"]), "whole Start on independent profile");
        Refuses(() => ApplicationLaunchProviderRequests.CaptureComponent(project, owner, directory, profile, "Unknown", profile.Version), "unknown component");
        Refuses(() => ApplicationLaunchProviderRequests.CaptureComponent(project, owner, directory, profile, "Api", "changed-version"), "stale profile");
        Refuses(() => ApplicationProfileStore.Validate(profile with { StartComponents = null }), "missing component mapping");
        Refuses(() => ApplicationProfileStore.Validate(profile with { Services = [profile.Services[0]] }), "missing service mapping");
        Refuses(() => ApplicationProfileStore.Validate(profile with { StartComponents = [new("Api", ["Web"]), new("Web", ["Api"])] }), "dependency cycle");
        Refuses(() => ApplicationProfileStore.Validate(profile with { StartComponents = [new("Api", []), new("Web", ["Unknown"])] }), "unknown dependency");
        File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, oldProfileSerializationPreserved = true, exactComponentSnapshot = true, callbacks = 0, installed = false }));
        Console.WriteLine("PASS opt-in component profile/capture/default compatibility: " + output);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Refuses(Action action, string name)
    {
        try { action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; }
        throw new Exception("Accepted " + name);
    }
}
