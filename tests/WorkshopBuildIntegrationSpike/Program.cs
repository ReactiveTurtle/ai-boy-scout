using System.Text.Json;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");

// Read production declarations as data, write only the owned experiment directory.
// In particular, do not use MSBuild evaluation or load any plugin DLL.
var output = Path.GetFullPath(Path.Combine("artifacts/workshop-build-integration", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
var input = Path.Combine(output, "before.sln");
var target = Path.Combine(output, "after.sln");
await File.WriteAllBytesAsync(input, await File.ReadAllBytesAsync("BoyScout.sln"));
var original = await SolutionSerializers.SlnFileV12.OpenAsync(input, CancellationToken.None);
var configurations = original.BuildTypes.SelectMany(build => original.Platforms.Select(platform => (build, platform))).ToArray();
var before = original.SolutionProjects.ToDictionary(project => project.FilePath,
    project => configurations.Select(config => project.GetProjectConfiguration(config.build, config.platform)).ToArray());
var projectPath = "src/Plugins/Optional/owned-integration-proof/OwnedIntegrationProof.csproj";
var projectFile = Path.Combine(output, projectPath);
Directory.CreateDirectory(Path.GetDirectoryName(projectFile)!);
var marker = Path.Combine(output, "msbuild-hook-must-not-run.txt");
await File.WriteAllTextAsync(projectFile,
    "<Project Sdk=\"Microsoft.NET.Sdk\"><Target Name=\"UnsafeInput\" BeforeTargets=\"Build\"><WriteLinesToFile File=\"" +
    System.Security.SecurityElement.Escape(marker) + "\" Lines=\"UNSAFE\" /></Target></Project>");

original.AddProject(projectPath);
await SolutionSerializers.SlnFileV12.SaveAsync(target, original, CancellationToken.None);
var restored = await SolutionSerializers.SlnFileV12.OpenAsync(target, CancellationToken.None);
Check(restored.SolutionProjects.Count == before.Count + 1, "Project count changed unexpectedly.");
foreach (var project in restored.SolutionProjects.Where(project => before.ContainsKey(project.FilePath)))
    Check(before[project.FilePath].SequenceEqual(configurations.Select(config => project.GetProjectConfiguration(config.build, config.platform))),
        "Existing configuration changed: " + project.FilePath);
var added = restored.SolutionProjects.Single(project => project.FilePath.Replace('\\', '/') == projectPath);
var mapped = configurations.Select(config => new
{
    config.build, config.platform,
    mapping = added.GetProjectConfiguration(config.build, config.platform)
}).ToArray();
Check(configurations.Length == 6 && mapped.All(item => item.mapping.Build), "Expected all six normal solution configurations to build the new project.");
Check(!File.Exists(marker), "A project hook was executed while editing solution data.");
var actualSolution = await File.ReadAllBytesAsync("BoyScout.sln");
var originalSolution = await File.ReadAllBytesAsync(input);
Check(actualSolution.SequenceEqual(originalSolution), "The production solution was changed.");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
{
    passed = true,
    sourceSolutionUnchanged = true,
    projectCount = restored.SolutionProjects.Count,
    existingMappingsPreserved = true,
    newConfigurationsBuild = mapped.Length,
    msbuildEvaluated = false,
    pluginCodeLoaded = false,
    limitation = "Serializer-only experiment; not a registrar, permission flow, atomic transaction or installed workshop proof."
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("PASS solution persistence data-only integration experiment: " + output);
await PlanChecks.RunAsync(output);
await JournalChecks.RunAsync(output);
await ProcessChecks.RunAsync(output);
await WriteChecks.RunAsync(output);
await RecoveryChecks.RunAsync(output);

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
