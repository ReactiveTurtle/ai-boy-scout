using System.Text.Json;
using ModuleContracts.Plugins;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed class WorktreeMrSearch(IPluginPublicApi api)
{
    public async Task<MrSearchView> FindAsync(Guid projectId, string directory, CancellationToken token)
    {
        var result = await api.ReadAsync("gitlab-mr-search", "find", "1.0", projectId, new() { ["directory"] = directory }, token);
        var status = result["statusCode"]?.GetValue<int>();
        if (status != 200)
        {
            var message = result["body"]?["error"]?.GetValue<string>() ?? "Проверьте поиск MR GitLab или укажите URL вручную.";
            if (status == 400) throw new ArgumentException(message);
            if (status == 403) throw new UnauthorizedAccessException(message);
            throw new InvalidOperationException(message);
        }
        return result["body"].Deserialize(CommentsJsonContext.Default.MrSearchView) ?? throw new InvalidOperationException("Поиск MR не вернул данные.");
    }
}
