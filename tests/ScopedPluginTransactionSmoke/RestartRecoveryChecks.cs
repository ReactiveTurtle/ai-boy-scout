using System.Text.Json;
using System.Text.Json.Nodes;
using TodoGraph.Plugins.Host;

internal static class RestartRecoveryChecks
{
    internal static string[] Run(string root)
    {
        const string id = "restart-proof"; var checkedCases = new List<string>();
        foreach (var name in new[] { "success", "not-recovered", "wrong-version", "receipt-identity", "baseline", "snapshot", "installed", "binding",
            "contract", "downgrade", "queued", "another-journal", "not-abandoned", "execution-possible" })
        {
            var fixture = Path.Combine(root, "restart-" + name); var catalog = Path.Combine(fixture, "app", "plugins");
            var original = Path.Combine(fixture, "original"); var next = Path.Combine(fixture, "next");
            var operation = Guid.NewGuid(); var store = PluginUpdateStartupFence.StoreFor(catalog);
            Package(original, "1.0.0"); Package(next, "1.1.0");
            var installed = Path.Combine(catalog, id); Directory.CreateDirectory(installed);
            foreach (var file in Directory.EnumerateFiles(original)) File.Copy(file, Path.Combine(installed, Path.GetFileName(file)));
            File.WriteAllText(Path.Combine(installed, PluginInstallation.FileName), "{\"projectId\":null,\"projectName\":null}");
            File.WriteAllText(Path.Combine(installed, "user-state.json"), "Retain original human draft and receipts");
            var transaction = PluginPackageTransaction.Prepare(catalog, store, operation, id, "1.0.0", original, next);
            var request = new PluginMaintenanceRequest("Update", catalog, id, operation, "1.0.0", original, next,
                transaction.Journal.PreviousPackageHash, transaction.Journal.NextPackageHash, "owned-restart-proof");
            var receipt = new PluginMaintenanceReceipt(1, request, "Recovered", "Owned fixture", DateTimeOffset.UtcNow, RestartRequired: true);
            var receiptPath = Path.Combine(store + ".requests", id, operation.ToString("N") + ".json");
            if (name == "execution-possible")
            { transaction.CaptureQuiescedData(); transaction.MovePrevious(); transaction.Publish(); transaction.MarkExecutionPossible(); }
            else if (name != "not-abandoned") transaction.AbandonBeforePublication();
            if (name == "not-recovered") receipt = receipt with { State = "Failed" };
            if (name == "receipt-identity") receipt = receipt with { Request = request with { Catalog = fixture } };
            PluginMaintenanceProtocol.Save(receiptPath, receipt);
            if (name == "baseline") File.AppendAllText(Path.Combine(original, "proof.dll"), "changed original");
            if (name == "snapshot") File.AppendAllText(Path.Combine(transaction.Previous, "proof.dll"), "changed snapshot");
            if (name == "installed") File.AppendAllText(Path.Combine(installed, "proof.dll"), "changed installed");
            if (name == "binding") File.WriteAllText(Path.Combine(installed, "disabled"), "New human decision");
            if (name is "contract" or "downgrade")
            {
                var path = Path.Combine(next, "plugin.json"); var manifest = JsonNode.Parse(File.ReadAllText(path))!;
                if (name == "contract") manifest["exports"] = new JsonArray("assignment-guard"); else manifest["version"] = "1.0.0";
                File.WriteAllText(path, manifest.ToJsonString());
            }
            if (name == "queued")
            {
                var pending = receipt with { State = "Queued", Request = request with { OperationId = Guid.NewGuid() } };
                PluginMaintenanceProtocol.Save(Path.Combine(store + ".requests", id, pending.Request.OperationId.ToString("N") + ".json"), pending);
            }
            if (name == "another-journal") PluginPackageTransaction.Prepare(catalog, store, Guid.NewGuid(), id, "1.0.0", original, next);
            var before = PluginPackageTree.Read(fixture).Fingerprint;
            try
            {
                PluginRestartRecovery.Validate(catalog, id, operation, name == "wrong-version" ? "0.9.0" : "1.0.0", original, next);
                if (name != "success") throw new Exception("Unsafe restart proof accepted: " + name);
            }
            catch (Exception error) when (name != "success" && error is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
            { Console.WriteLine("PASS restart proof refused " + name + ": " + error.Message); }
            if (before != PluginPackageTree.Read(fixture).Fingerprint) throw new Exception("Restart proof changed files: " + name);
            checkedCases.Add(name);
        }
        Console.WriteLine("PASS read-only addressed restart recovery proof: " + checkedCases.Count + " cases.");
        return checkedCases.ToArray();

        static void Package(string directory, string version)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new
            { id = "restart-proof", name = "Owned recovery fixture", version, apiVersion = 1, assembly = "proof.dll", runtimeMode = "isolated-v1", contributions = Array.Empty<object>() }));
            File.WriteAllText(Path.Combine(directory, "proof.dll"), "Fake fixture bytes, NEVER EXECUTED: " + version);
        }
    }
}
