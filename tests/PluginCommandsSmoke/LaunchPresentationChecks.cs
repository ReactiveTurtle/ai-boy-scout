using System.Text.Json;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class LaunchPresentationChecks
{
    internal static void Run()
    {
        var source = new[] { new ApplicationLaunchPresentationEntry("Api"), new ApplicationLaunchPresentationEntry("Proxy", true) };
        var manifest = new PluginManifest("fixture-provider", "Fixture", "1.0.0", 1, "fixture.dll", [])
            { RuntimeMode = "isolated-v1", Exports = ["application-launch-provider"], LaunchPresentation = source };
        var snapshot = ApplicationLaunchPresentationContracts.Snapshot(manifest);
        source[0] = new("Changed");
        Check(snapshot[0].Component == "Api" && snapshot[1].Infrastructure, "Mutable source/order/role leaked across host boundary.");
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        PluginPublicApiDeclaration.ValidateManifest(json);
        Reject(() => ApplicationLaunchPresentationContracts.Snapshot(manifest with { LaunchPresentation = [new("Api"), new("api")] }));
        Reject(() => ApplicationLaunchPresentationContracts.Snapshot(manifest with { LaunchPresentation = [new("../bad")] }));
        Reject(() => ApplicationLaunchPresentationContracts.Snapshot(manifest with { LaunchPresentation = Enumerable.Range(0, 33).Select(index => new ApplicationLaunchPresentationEntry("Api" + index)).ToArray() }));
        Reject(() => ApplicationLaunchPresentationContracts.Snapshot(manifest with { Exports = [] }));
        foreach (var value in new[] { "null", "{}", "[{\"component\":\"Api\",\"infrastructure\":\"yes\"}]", "[{\"component\":\"Api\",\"extra\":true}]", "[{}]" })
            Reject(() => PluginPublicApiDeclaration.ValidateManifest("{\"launchPresentation\":" + value + "}"));
        Reject(() => PluginPublicApiDeclaration.ValidateManifest("{\"LaunchPresentation\":[]}"));
        Check(ApplicationLaunchPresentationContracts.Snapshot(manifest with { LaunchPresentation = null }).Count == 0, "Legacy provider default changed.");
        Console.WriteLine("PASS launch presentation: bounded manifest syntax, export-only metadata, snapshot/order/default compatibility. No callbacks.");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Reject(Action action)
    {
        try { action(); } catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { return; }
        throw new Exception("Malformed launch presentation accepted.");
    }
}
