using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ConnectionView))]
[JsonSerializable(typeof(GitLabConnection.Saved))]
[JsonSerializable(typeof(SaveConnectionRequest))]
[JsonSerializable(typeof(DisconnectConnectionRequest))]
[JsonSerializable(typeof(SendRequest))]
[JsonSerializable(typeof(GitLabPage))]
internal partial class ConnectionJson : JsonSerializerContext;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SendRequest(Guid RequestId, string Revision, string Resource, string Method, string? Content);
internal sealed record GitLabPage(int Status, byte[] Data, string? NextPage);

internal sealed class GitLabTransport(GitLabConnection connection, HttpClient http) : IDisposable
{
    private readonly SemaphoreSlim slots = new(8, 8);
    private const string Project = @"projects/[^/?#]+";
    private const string Mr = Project + @"/merge_requests/[1-9][0-9]*";
    private const string Discussion = Mr + @"/discussions/[a-zA-Z0-9_-]+";
    private static bool Matches(string value, string pattern) => Regex.IsMatch(value, @"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public Task<IResult> Read(Guid project, string revision, string resource, HttpContext context, CancellationToken token)
    {
        var caller = context.Features.Get<PluginPublicReadContext>();
        if (caller is not { OperationId: "read", ContractVersion: "1.0" } || caller.ProjectId != project)
            return Task.FromResult(Results.StatusCode(StatusCodes.Status403Forbidden));
        var allowed = caller.CallerId switch
        {
            "gitlab-mr-search" => Matches(resource, Project + @"(/merge_requests\?scope=all&state=all&source_branch=[^&]+&per_page=100&page=[0-9]+)?") || Matches(resource, Mr),
            "gitlab-comments" => Matches(resource, "user|" + Mr + @"(/discussions|/versions(/[0-9]+)?)?(\?[^#]*)?|" + Project + @"/repository/(tree|files/[^/?]+)\?[^#]+"),
            _ => false
        };
        if (!allowed) return Task.FromResult(Results.StatusCode(StatusCodes.Status403Forbidden));
        return Dispatch(project, revision, resource, null, token);
    }

    public Task<IResult> Send(Guid project, SendRequest request, HttpContext context, CancellationToken token)
    {
        var caller = context.Features.Get<PluginPublicCommandContext>();
        if (caller is not { CallerId: "gitlab-comments", OperationId: "send", ContractVersion: "1.0" } ||
            caller.ProjectId != project || caller.RequestId != request.RequestId)
            throw new UnauthorizedAccessException("Требуется подтверждённое действие замечаний.");
        return Dispatch(project, request.Revision, request.Resource, request, token);
    }

    private async Task<IResult> Dispatch(Guid project, string revision, string resource, SendRequest? write, CancellationToken token)
    {
        if (!await slots.WaitAsync(0, token)) throw new InvalidOperationException("GitLab занят. Повторите чтение позже.");
        try
        {
            var access = connection.Capture(project);
            if (access.Server == null || revision != access.Revision) throw new InvalidOperationException("Подключение GitLab изменилось. Обновите данные.");
            var root = new Uri(access.Server, "api/v4/");
            var uri = new Uri(root, resource);
            if (uri.AbsoluteUri != root.AbsoluteUri + resource || resource.Contains('#') || resource.Any(char.IsControl)) throw new ArgumentException("Некорректный адрес ресурса GitLab.");
            if (resource.StartsWith("projects/", StringComparison.Ordinal))
            {
                var name = resource.Split('/')[1];
                // A known MR exposes its fork source as a numeric ID, not a path.
                // Permit only an exact positive-ID project metadata GET, never numeric MR/write routes.
                var numericProject = write is null && Matches(resource, @"projects/[1-9][0-9]*") &&
                    long.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0;
                if (!numericProject)
                {
                    var canonical = access.Address(new Uri(access.Server, name.Replace("%2F", "/") + "/-/merge_requests/1").AbsoluteUri);
                    if (Uri.EscapeDataString(canonical.Project) != name) throw new ArgumentException("Некорректное имя проекта GitLab.");
                }
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (write != null)
            {
                request.Method = write.Method switch
                {
                    "POST" when access.AllowWrites && Matches(resource, Discussion + "/notes") => HttpMethod.Post,
                    "PUT" when access.AllowResolveDiscussions && Matches(resource, Discussion) => HttpMethod.Put,
                    "DELETE" when access.AllowDeleteOwnNotes && Matches(resource, Discussion + "/notes/[1-9][0-9]*") => HttpMethod.Delete,
                    _ => throw new UnauthorizedAccessException("Действие GitLab запрещено настройкой проекта.")
                };
                if (string.IsNullOrWhiteSpace(access.Token)) throw new InvalidOperationException("Укажите токен GitLab.");
                if (request.Method != HttpMethod.Delete)
                {
                    using var document = JsonDocument.Parse(write.Content ?? "{}");
                    var field = document.RootElement.EnumerateObject().Single();
                    if (request.Method == HttpMethod.Post ? field.Name != "body" || field.Value.ValueKind != JsonValueKind.String
                        : field.Name != "resolved" || field.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException("Некорректное действие GitLab.");
                    request.Content = new StringContent(write.Content!, Encoding.UTF8, "application/json");
                }
                // The caller owns the business receipt. Keep a durable one-shot admission across restarts too.
                var folder = Path.Combine(connection.Folder, "sent", project.ToString("N"));
                PluginGit.DemandPlain(folder); Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, write.RequestId.ToString("N"));
                using var marker = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                marker.WriteByte(1); marker.Flush(true);
            }
            if (!string.IsNullOrWhiteSpace(access.Token)) request.Headers.Add("PRIVATE-TOKEN", access.Token);
            connection.DemandRevision(project, revision);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            using var buffer = new MemoryStream();
            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                var chunk = new byte[16384]; int count;
                while ((count = await stream.ReadAsync(chunk, token)) > 0)
                {
                    if (buffer.Length + count > 4 * 1024 * 1024) throw new InvalidOperationException("Страница GitLab больше 4 МиБ.");
                    buffer.Write(chunk, 0, count);
                }
            }
            var next = response.Headers.TryGetValues("X-Next-Page", out var values) ? values.Single().Trim() : null;
            connection.DemandRevision(project, revision);
            return Results.Json(new GitLabPage((int)response.StatusCode, buffer.ToArray(), next), ConnectionJson.Default.GitLabPage);
        }
        finally { slots.Release(); }
    }
    public void Dispose() => slots.Dispose();
}
