using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Plugins;

internal static class PluginTabFixtureChecks
{
    public static async Task PrepareAsync(string packages, CancellationToken token)
    {
        await Package("fixture-tabs", "Вкладки проверочного плагина", null,
            [("tg-fixture-tab-first", "Данные плагина"), ("tg-fixture-tab-second", "Длинная вкладка плагина с русским названием")]);
        await Package("fixture-foreign-tabs", "Вкладки чужого проекта", Guid.NewGuid(), [("tg-fixture-tab-foreign", "Чужая вкладка")]);
        var original = await File.ReadAllTextAsync(Path.Combine(packages, "fixture-tabs", "plugin.json"), token);
        foreach (var (id, defect) in new[] { ("fixture-tabs-no-title", "missing"), ("fixture-tabs-long-title", "oversized"), ("fixture-tabs-duplicate", "duplicate") })
        {
            var folder = Path.Combine(packages, id); Directory.CreateDirectory(Path.Combine(folder, "ui"));
            var manifest = JsonNode.Parse(original)!; manifest["id"] = id;
            if (defect == "missing") manifest["contributions"]![0]!.AsObject().Remove("title");
            if (defect == "oversized") manifest["contributions"]![0]!["title"] = new string('я', 81);
            if (defect == "duplicate") manifest["contributions"]![1]!["element"] = manifest["contributions"]![0]!["element"]!.DeepClone();
            await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), manifest.ToJsonString(), token);
            await File.WriteAllTextAsync(Path.Combine(folder, "ui", "main.js"), "throw new Error('Invalid tab package must not execute');", token);
        }
        async Task Package(string id, string name, Guid? owner, (string Element, string Title)[] tabs)
        {
            var folder = Path.Combine(packages, id); Directory.CreateDirectory(Path.Combine(folder, "ui"));
            var manifest = new { id, name, version = "1.0.0", apiVersion = 1,
                contributions = tabs.Select((tab, index) => new { slot = "worktree.tab", entry = "ui/main.js", element = tab.Element, title = tab.Title, order = index + 100 }) };
            await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), JsonSerializer.Serialize(manifest), token);
            if (owner is not null) await File.WriteAllTextAsync(Path.Combine(folder, ".todograph-installation.json"), JsonSerializer.Serialize(new { projectId = owner, projectName = "Другой проект" }), token);
            var code = "const counts = globalThis.fixtureTabMounts ??= {};\n";
            foreach (var tab in tabs)
                code += "customElements.define(" + JsonSerializer.Serialize(tab.Element) + ", class extends HTMLElement { constructor() { super(); this.attachShadow({mode:'open'}); this.shadowRoot.innerHTML = '<style>:host{display:block;padding:16px}input{font-size:1rem}label{display:grid;gap:8px}</style><h2></h2><p class=address></p><label>Черновик вкладки<input aria-label=\"Черновик вкладки\"></label>'; this.shadowRoot.querySelector('h2').textContent = " + JsonSerializer.Serialize(tab.Title) + "; } connectedCallback(){ counts[this.localName] = (counts[this.localName] ?? 0) + 1; } set context(value) { this.value = value; this.shadowRoot.querySelector('.address').textContent = value.projectId + ' · ' + value.directory; } get context(){return this.value;} });\n";
            await File.WriteAllTextAsync(Path.Combine(folder, "ui", "main.js"), code, token);
        }
    }
    public static async Task RunAsync(string output, string baseUrl, Guid projectId, string directory, HttpClient client, CancellationToken token)
    {
        if (typeof(PluginContribution).GetConstructor([typeof(string), typeof(string), typeof(string), typeof(int)]) is null)
            throw new Exception("Previous positional PluginContribution ABI was removed");
        var catalog = await client.GetFromJsonAsync<JsonElement>("/api/plugins", token);
        var tabs = catalog.GetProperty("plugins").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "fixture-tabs").GetProperty("contributions");
        if (tabs.GetArrayLength() != 2 || tabs[0].GetProperty("title").GetString() != "Данные плагина") throw new Exception("Tab title/multiple contribution projection missing");
        var rejected = catalog.GetProperty("errors").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToHashSet();
        if (!new[] { "fixture-tabs-no-title", "fixture-tabs-long-title", "fixture-tabs-duplicate" }.All(rejected.Contains)) throw new Exception("Host accepted invalid or ambiguous tab metadata");
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/PluginWorkflowSmoke/plugin-tabs-browser.mjs", baseUrl, projectId.ToString(), directory, output }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token);
        if (browser.ExitCode != 0) throw new Exception("Plugin-owned worktree tabs Chrome check failed");
        Console.WriteLine("PASS plugin-owned worktree tabs, multiple contributions, previous constructor ABI, scoped lifecycle. " + output);
    }
}
