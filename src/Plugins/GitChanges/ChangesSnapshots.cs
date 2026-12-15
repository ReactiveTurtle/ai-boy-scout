using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
namespace TodoGraph.GitChangesPlugin;
public sealed class ChangesSnapshots(IServiceScopeFactory scopes, IConfiguration configuration) : BackgroundReadCache(scopes, configuration, "git-changes")
{
    protected override IReadOnlyList<string> Parts => ["local", "parent"];
    protected override async Task<JsonObject> ReadAsync(IServiceProvider services, Guid project, string repository, string directory, string part, CancellationToken token)
    {
        if (part == "local")
        {
            var state = await services.GetRequiredService<IPluginGitChangesReader>().ReadAsync(project, directory, token);
            if (state.Staged.State != "Ready" || state.Unstaged.State != "Ready") throw new IOException(state.Staged.Message ?? state.Unstaged.Message ?? "Группы Diff не подтверждены.");
            return JsonSerializer.SerializeToNode(state, ChangesJson.Options)!.AsObject();
        }
        if (part != "parent") throw new ArgumentException("Неизвестный вид фонового сравнения.");
        var parent = await services.GetRequiredService<IGitParentDiffReader>().ReadParentChangesAsync(repository, directory, token);
        if (parent.State != "Ready") throw new IOException((parent.Message ?? "Родительское сравнение не подтверждено.") +
            (parent.ParentCandidates.Count > 0 ? " Возможные родительские ветки: " + string.Join(", ", parent.ParentCandidates) + ". Выберите другую рабочую копию с определённым родителем либо уточните его в исходном Git-сценарии; автоматический выбор не выполняется." : ""));
        return JsonSerializer.SerializeToNode(parent, ChangesJson.Options)!.AsObject();
    }
}
