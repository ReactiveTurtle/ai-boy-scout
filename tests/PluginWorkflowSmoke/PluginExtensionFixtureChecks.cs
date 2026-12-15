using System.Diagnostics;
using System.Text.Json;

internal static class PluginExtensionFixtureChecks
{
    public static async Task PrepareAsync(string packages, Guid projectId, CancellationToken token)
    {
        var hasChat = false;
        foreach (var folder in Directory.EnumerateDirectories(packages))
        {
            var path = Path.Combine(folder, "plugin.json"); if (!File.Exists(path)) continue;
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(path, token));
            if (manifest.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == "development-chat") { hasChat = true; break; }
        }
        if (!hasChat) throw new InvalidOperationException("Extension surfaces smoke requires the actual prepared development-chat package in --plugin-catalog for composer reachability. The selected catalog is missing it; do not replace or skip the composer scenario.");
        var navigationSdk = await File.ReadAllTextAsync("src/Plugins/UI/navigation.mjs", token);
        await Package("fixture-surfaces", "Проверочные расширения проекта", projectId,
            [("project.tab", "tg-fixture-project-first", "Обзор проектного расширения", "project-first.js"),
             ("project.tab", "tg-fixture-project-second", "Длинное русское название дополнительного раздела проекта для проверки переносов", "project-second.js"),
             ("worktree.panel", "tg-fixture-panel-fast", "Быстрая панель рабочей копии", "panel-fast.js"),
             ("worktree.panel", "tg-fixture-panel-slow", "Независимая медленная панель с длинным русским названием", "panel-slow.js"),
             ("worktree.panel", "tg-fixture-panel-error", "Панель с повторной загрузкой", "panel-error.js"),
             ("worktree.tab", "tg-fixture-surface-tab", "Вкладка рядом с панелями", "tab.js"),
             ("worktree.tab", "tg-fixture-surface-other", "Вторая вкладка рядом с панелями", "tab-other.js")]);
        await Package("fixture-foreign-surfaces", "Чужие расширения", Guid.NewGuid(),
            [("project.tab", "tg-fixture-foreign-project", "Чужой проектный раздел", "foreign-project.js"),
             ("worktree.panel", "tg-fixture-foreign-panel", "Чужая панель", "foreign-panel.js"),
             ("page", "tg-fixture-foreign-page", "Чужая глобальная страница", "foreign-page.js")]);
        await Package("fixture-z-global-surface", "Вторая общая проверочная страница", null,
            [("page", "tg-fixture-z-global-page", "Вторая общая страница", "global-page.js")]);
        await Package("fixture-global-surface", "Общая проверочная страница", null,
            [("page", "tg-fixture-global-page", "Общая страница", "global-page.js"),
             ("worktree.tab", "tg-fixture-global-tab", "Вкладка другого проверочного пакета", "global-tab.js")]);

        async Task Package(string id, string name, Guid? owner, (string Slot, string Element, string Title, string Entry)[] contributions)
        {
            var folder = Path.Combine(packages, id); Directory.CreateDirectory(Path.Combine(folder, "ui"));
            await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), JsonSerializer.Serialize(new
            {
                id, name, version = "1.0.0", apiVersion = 1,
                // Deliberately reversed declaration order and identical priorities:
                // host positions must use the technical ordinal key, not registration/import timing.
                contributions = contributions.Reverse().Select(item =>
                {
                    var contribution = new Dictionary<string, object> { ["slot"] = item.Slot, ["element"] = item.Element,
                        ["title"] = item.Title, ["entry"] = "ui/" + item.Entry, ["order"] = 100 };
                    if (item.Slot == "worktree.tab") contribution["aliases"] = item.Element == "tg-fixture-surface-tab"
                        ? new[] { "compat-view", "fixture-review" } : item.Element == "tg-fixture-global-tab" ? new[] { "global-view" } : Array.Empty<string>();
                    return contribution;
                })
            }), token);
            // Runtime assets are JS bundles; exercise the exact source helper as a JS module fixture artifact.
            await File.WriteAllTextAsync(Path.Combine(folder, "ui", "navigation.js"), navigationSdk, token);
            if (owner is not null) await File.WriteAllTextAsync(Path.Combine(folder, ".todograph-installation.json"),
                JsonSerializer.Serialize(new { projectId = owner, projectName = owner == projectId ? "Проект проверочных расширений" : "Другой проект" }), token);
            foreach (var item in contributions)
            {
                var code = """
                    import { navigateContribution } from './navigation.js';
                    const events = globalThis.fixtureSurfaceEvents ??= [];
                    customElements.define(ELEMENT, class extends HTMLElement {
                      constructor() {
                        super(); this.attachShadow({mode:'open'}); this.version = 0;
                        this.shadowRoot.innerHTML = '<style>:host{display:block;min-width:0}p{overflow-wrap:anywhere;line-height:1.5}label{display:grid;gap:.5rem}input{box-sizing:border-box;min-width:0;width:100%;font:inherit;font-size:1rem}button{font:inherit;font-size:.875rem;padding:.6rem}*{box-sizing:border-box}</style><p class="address"></p><p class="navigation"></p><label>Черновик расширения<input aria-label="Черновик расширения"></label><p class="result"></p><button type="button">Открыть вкладку расширения</button><p class="navigation-result"></p>';
                        this.shadowRoot.querySelector('button').addEventListener('click', event => {
                          const accepted = navigateContribution(event.currentTarget, { slot:'worktree.tab', alias:'fixture-review', query:{fixtureAnchor:'from-source'}, fragment:'fixture-target' });
                          this.shadowRoot.querySelector('.navigation-result').textContent = accepted ? 'accepted' : 'unhandled';
                        });
                      }
                      requestNavigation(intent) { return navigateContribution(this, intent); }
                      connectedCallback() { events.push({kind:'mount', element:this.localName}); }
                      disconnectedCallback() { this.version++; clearTimeout(this.timer); events.push({kind:'unmount', element:this.localName}); }
                      set context(value) {
                        const previous = this.value; this.value = value;
                        if (previous && (previous.projectId !== value.projectId || previous.directory !== value.directory)) this.shadowRoot.querySelector('input').value = '';
                        const version = ++this.version; clearTimeout(this.timer);
                        this.shadowRoot.querySelector('.address').textContent = JSON.stringify(value);
                        this.shadowRoot.querySelector('.navigation').textContent = location.href;
                        events.push({kind:'context', element:this.localName, ...value});
                        this.timer = setTimeout(() => {
                          if (this.isConnected && version === this.version) this.shadowRoot.querySelector('.result').textContent = value.directory ?? 'Глобальная страница';
                        }, 120);
                      }
                      get context() { return this.value; }
                    });
                    """.Replace("ELEMENT", JsonSerializer.Serialize(item.Element));
                await File.WriteAllTextAsync(Path.Combine(folder, "ui", item.Entry), code, token);
            }
        }
    }

    public static async Task RunAsync(string output, string baseUrl, Guid projectId, string repository, string directory, CancellationToken token)
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/PluginWorkflowSmoke/extension-surfaces-browser.mjs", baseUrl, projectId.ToString(), repository, directory, output }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token);
        if (browser.ExitCode != 0) throw new Exception("Extension surfaces Chrome check failed");
        Console.WriteLine("PASS project.tab/worktree.panel visible Chrome fixture. " + output);
    }
}
