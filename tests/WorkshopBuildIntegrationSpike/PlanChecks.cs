using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;
using TodoGraph.Api.Workshop;

internal static class PlanChecks
{
    internal static async Task RunAsync(string output)
    {
        var root = Path.Combine(output, "owned-platform");
        var modulesPath = Path.Combine(root, "src/Modules/modules.json");
        var solutionPath = Path.Combine(root, "BoyScout.sln");
        Directory.CreateDirectory(Path.GetDirectoryName(modulesPath)!);
        await File.WriteAllBytesAsync(modulesPath, await File.ReadAllBytesAsync("src/Modules/modules.json"));
        await File.WriteAllBytesAsync(solutionPath, await File.ReadAllBytesAsync("BoyScout.sln"));
        var originalModules = await File.ReadAllBytesAsync(modulesPath);
        var originalSolution = await File.ReadAllBytesAsync(solutionPath);
        var directory = Path.Combine(root, "src/Plugins/Optional/integration-proof");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), """{"id":"integration-proof","name":"Owned proof","version":"1.0.0","apiVersion":1,"assembly":"IntegrationProof.dll","contributions":[]}""");
        var plugin = new WorkshopSourcePlugin(WorkshopPluginCatalog.Key("todograph", root, directory), "todograph", "Owned", Guid.NewGuid(), root, directory, "integration-proof", "Owned proof");
        const string project = "IntegrationProof.csproj";
        const string content = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><AssemblyName>IntegrationProof</AssemblyName></PropertyGroup>
              <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App"/><ProjectReference Include="../../../Modules/Contracts/ModuleContracts.csproj"/><ProjectReference Include="../../Shared/PluginSupport.csproj"/></ItemGroup>
            </Project>
            """;
        var plan = await WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, project, "absent", content, CancellationToken.None);
        Check(plan.Files.Count == 3 && plan.Files.Last().BeforeRevision == "absent" && plan.Owner == "WorkshopPlugin:integration-proof", "Plan should describe exactly project + inventory + solution.");
        Check(!File.Exists(Path.Combine(directory, project)), "Preparing a proposal wrote source before approval.");
        var currentModules = await File.ReadAllBytesAsync(modulesPath);
        var currentSolution = await File.ReadAllBytesAsync(solutionPath);
        Check(currentModules.SequenceEqual(originalModules) && currentSolution.SequenceEqual(originalSolution), "Planning changed the owner's build files.");
        var updatedModules = JsonNode.Parse(plan.Files[0].After)!;
        Check(updatedModules["modules"]![plan.Owner]![0]!.GetValue<string>() == plan.Project, "Owner was not bound to the exact source project.");
        updatedModules["modules"]!.AsObject().Remove(plan.Owner);
        Check(JsonNode.DeepEquals(updatedModules, JsonNode.Parse(originalModules)), "Unrelated inventory changed in the proposal.");
        using var proposedStream = new MemoryStream(plan.Files[1].After);
        using var originalStream = new MemoryStream(originalSolution);
        var proposed = await SolutionSerializers.SlnFileV12.OpenAsync(proposedStream, CancellationToken.None);
        var before = await SolutionSerializers.SlnFileV12.OpenAsync(originalStream, CancellationToken.None);
        Check(proposed.SolutionProjects.Count == before.SolutionProjects.Count + 1, "Unexpected solution delta.");
        foreach (var old in before.SolutionProjects)
        {
            var unchanged = proposed.FindProject(old.FilePath) ?? throw new Exception("An existing project disappeared.");
            Check(unchanged.Id == old.Id && unchanged.Parent?.Path == old.Parent?.Path, "An existing project identity/folder changed.");
            foreach (var build in before.BuildTypes) foreach (var platform in before.Platforms)
                Check(unchanged.GetProjectConfiguration(build, platform) == old.GetProjectConfiguration(build, platform), "An existing build mapping changed.");
        }
        Check(proposed.FindProject(plan.Project)?.Parent?.Path == "/src/Plugins/", "New project should use the existing Plugins solution folder.");
        var repeated = await WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, project, "absent", content, CancellationToken.None);
        Check(plan.Fingerprint == repeated.Fingerprint, "The same exact data must have one stable approval fingerprint.");
        var anotherRegistration = await WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin with { ProjectId = Guid.NewGuid() }, project, "absent", content, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(output, "identity-fingerprints.json"), JsonSerializer.Serialize(new
        {
            original = new { plan.ProjectId, plan.Fingerprint },
            another = new { anotherRegistration.ProjectId, anotherRegistration.Fingerprint },
            independentlyExpectedOriginal = ExpectedFingerprint(plan),
            independentlyExpectedAnother = ExpectedFingerprint(anotherRegistration),
            assembly = typeof(WorkshopBuildIntegrationPlanner).Assembly.Location,
            moduleId = typeof(WorkshopBuildIntegrationPlanner).Module.ModuleVersionId
        }, new JsonSerializerOptions { WriteIndented = true }));
        Check(anotherRegistration.ProjectId != plan.ProjectId, "The negative fixture did not change the registration identity.");
        Check(plan.Fingerprint == ExpectedFingerprint(plan) && anotherRegistration.Fingerprint == ExpectedFingerprint(anotherRegistration), "The production fingerprint differs from independent SHA256 reconstruction.");
        Check(anotherRegistration.Fingerprint != plan.Fingerprint, "Another registered owner identity must not inherit consent.");
        await File.WriteAllTextAsync(Path.Combine(directory, "README.md"), "Independent user edit");
        var afterEdit = await WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, project, "absent", content, CancellationToken.None);
        Check(afterEdit.Fingerprint != plan.Fingerprint, "A source change must invalidate old approval.");
        await Reject(() => WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin with { OwnerId = "foreign" }, project, "absent", content, CancellationToken.None));
        await Reject(() => WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, "../escape.csproj", "absent", content, CancellationToken.None));
        await Reject(() => WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, project, "stale", content, CancellationToken.None));
        foreach (var invalid in new[]
        {
            content.Replace("</Project>", "<Target Name=\"Run\" BeforeTargets=\"Build\"/></Project>"),
            content.Replace("</Project>", "<Import Project=\"outside.targets\"/></Project>"),
            content.Replace("<TargetFramework>", "<TargetFramework Condition=\"'x'=='x'\">"),
            content.Replace("net10.0", "net9.0"),
            content.Replace("<AssemblyName>IntegrationProof", "<AssemblyName>$(Injected)"),
            content.Replace("../../../Modules/Contracts/ModuleContracts.csproj", "../../../../outside/ModuleContracts.csproj"),
            content.Replace("../../Shared/PluginSupport.csproj", "../../../TodoGraph.Infrastructure/TodoGraph.Infrastructure.csproj"),
            content.Replace("<FrameworkReference", "<PackageReference"),
            "<!DOCTYPE Project [<!ENTITY bad SYSTEM 'file:///outside'>]>" + content
        }) await Reject(() => WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, project, "absent", invalid, CancellationToken.None));
        var manifestPath = Path.Combine(directory, "plugin.json");
        var manifestBefore = await File.ReadAllTextAsync(manifestPath);
        await File.WriteAllTextAsync(manifestPath, manifestBefore.Replace("IntegrationProof.dll", "modulecontracts.dll"));
        await Reject(() => WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, "modulecontracts.csproj", "absent", content.Replace("IntegrationProof", "modulecontracts"), CancellationToken.None));
        await File.WriteAllTextAsync(manifestPath, manifestBefore);
        var buildHook = Path.Combine(directory, "Directory.Build.props");
        await File.WriteAllTextAsync(buildHook, "<Project/>");
        await Reject(() => WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, project, "absent", content, CancellationToken.None));
        File.Delete(buildHook); // This test created exactly this owned fixture file.
        var modules = JsonNode.Parse(originalModules)!;
        modules["modules"]!["AnotherOwner"] = new JsonArray(JsonValue.Create(plan.Project));
        await File.WriteAllTextAsync(modulesPath, modules.ToJsonString());
        await Reject(() => WorkshopBuildIntegrationPlanner.PrepareAsync(root, plugin, project, "absent", content, CancellationToken.None));
        await File.WriteAllTextAsync(Path.Combine(output, "plan-result.json"), JsonSerializer.Serialize(new
        {
            passed = true, planOnly = true, ownerAndPathsBound = true, preservesExistingInventoryAndMappings = true,
            stableExactFingerprint = true, changedSourceInvalidatesApproval = true, unsupportedBuildInputsRejected = true,
            arbitraryImplementationReferencesRejected = true, sourceAndBuildFilesNotWrittenByPlanner = true,
            limitations = new[] { "No consent UI yet", "No metadata transaction/recovery yet", "No installed workshop integration" }
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS host-only integration proposal/security checks: " + output);
    }

    private static async Task Reject(Func<Task<WorkshopBuildIntegrationPlan>> action)
    {
        try { await action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or UnauthorizedAccessException or System.Xml.XmlException) { return; }
        throw new Exception("Unsafe or stale integration proposal was accepted.");
    }
    private static string ExpectedFingerprint(WorkshopBuildIntegrationPlan plan)
    {
        var value = plan.Root + "\n" + plan.ProjectId.ToString("N") + "\n" + plan.Key + "\n" + plan.SourceRevision + "\n" + plan.Owner + "\n" +
            string.Join("\n", plan.Files.Select(file => file.Path + "\0" + file.BeforeRevision + "\0" + Convert.ToHexString(SHA256.HashData(file.After))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
