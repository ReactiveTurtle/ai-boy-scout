using System.Globalization;
using System.Text.Json;

namespace TodoGraph.TasksPlugin;

internal sealed record JiraAccount(string BaseUrl, string Key, string Name, string DisplayName);
internal sealed record JiraAccountRead(JiraAccount Account, int ConnectionRevision, DateTimeOffset ObservedAt);
internal sealed record JiraAssignedIssue(string Id, string Key, string Title, string StatusId, string Status,
    string? AssigneeKey, string? AssigneeName, string? AssigneeDisplayName, DateTimeOffset UpdatedAt, JiraIssueSprints? Sprints = null);
internal sealed record JiraAssignedPage(JiraAccount Account, IReadOnlyList<JiraAssignedIssue> Items, int StartAt,
    int? NextStartAt, int Total, int ConnectionRevision, DateTimeOffset ObservedAt);
internal sealed record JiraIssueRead(JiraAccount Account, JiraAssignedIssue Issue, int ConnectionRevision, DateTimeOffset ObservedAt);
internal sealed record JiraDiscoveryPage(JiraAccount Account, IReadOnlyList<string> Ids, int? NextStartAt,
    int ConnectionRevision, DateTimeOffset ObservedAt);

internal sealed partial class JiraSource
{
    internal const int AssignedPageSize = 50;
    internal const int AssignedMaximumStart = 10000;
    private const string IssueFields = "summary,status,assignee,updated";

    internal Task<JiraAccountRead> Account(Guid? project, CancellationToken token) => ReadTasks(project, async (credentials, cancellation) =>
        new JiraAccountRead(await AccountCore(credentials, cancellation), credentials.Revision, DateTimeOffset.UtcNow), token);

    // One bounded page per call; never infer reassignment from absence in a changing search.
    internal Task<JiraAssignedPage> Assigned(Guid? project, JiraAccount expected, int startAt, CancellationToken token, IReadOnlyList<string>? excludedStatuses = null)
    {
        if (startAt < 0 || startAt > AssignedMaximumStart) throw new ArgumentException("Страница назначений должна быть от 0 до 10000. Достигнутый предел не означает конец списка.");
        if (excludedStatuses?.Count > 128 || excludedStatuses?.Any(id => !JiraStatuses.NumericId(id)) == true) throw new ArgumentException("Исключения загрузки должны содержать до 128 числовых ID статусов Jira.");
        var excluded = (excludedStatuses ?? []).ToHashSet(StringComparer.Ordinal);
        return ReadTasks(project, async (credentials, cancellation) =>
        {
            var account = await PinnedAccount(credentials, expected, cancellation);
            var sprint = await SprintField(credentials, cancellation);
            var jql = Uri.EscapeDataString("assignee = currentUser()" + (excluded.Count == 0 ? "" : " AND status NOT IN (" + string.Join(',', excluded.Order(StringComparer.Ordinal)) + ")") + " ORDER BY id ASC");
            using var data = await Get(credentials, $"/rest/api/2/search?jql={jql}&startAt={startAt.ToString(CultureInfo.InvariantCulture)}&maxResults=50&fields={IssueProjection(sprint)}", 1024 * 1024, cancellation);
            var root = data.RootElement;
            var actualStart = root.GetProperty("startAt").GetInt32();
            var maximum = root.GetProperty("maxResults").GetInt32();
            var total = root.GetProperty("total").GetInt32();
            var issues = root.GetProperty("issues");
            if (actualStart != startAt || maximum is < 1 or > AssignedPageSize || total < 0 ||
                issues.ValueKind != JsonValueKind.Array || issues.GetArrayLength() > maximum)
                throw TasksShape();
            var items = issues.EnumerateArray().Select(value => AssignedIssue(value, sprint)).ToArray();
            var end = checked(startAt + items.Length);
            if (items.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != items.Length ||
                items.Select(item => item.Key).Distinct(StringComparer.Ordinal).Count() != items.Length ||
                items.Any(item => item.AssigneeKey != account.Key || excluded.Contains(item.StatusId)) ||
                items.Length > 0 && end > total || items.Length == 0 && startAt < total)
                throw TasksShape();
            // A smaller server-side page is legitimate. Advance by received items, not 50.
            // NextStartAt may exceed our admission limit: consumers must surface capacity,
            // not quietly replace that cursor with null and label an incomplete list complete.
            return new JiraAssignedPage(account, items, startAt, end < total ? end : null, total, credentials.Revision, DateTimeOffset.UtcNow);
        }, token);
    }

    internal Task<JiraIssueRead> Issue(Guid? project, JiraAccount expected, string id, CancellationToken token)
    {
        if (!IssueId(id)) throw new ArgumentException("Для чтения сохранённой задачи нужен положительный числовой Jira ID, не URL или путь.");
        return ReadTasks(project, async (credentials, cancellation) =>
        {
            var account = await PinnedAccount(credentials, expected, cancellation);
            var sprint = await SprintField(credentials, cancellation);
            using var data = await Get(credentials, $"/rest/api/2/issue/{id}?fields={IssueProjection(sprint)}", 65536, cancellation);
            var issue = AssignedIssue(data.RootElement, sprint);
            if (issue.Id != id) throw TasksShape();
            // Another assignee or null is valid here: retaining observations is the caller's job.
            return new JiraIssueRead(account, issue, credentials.Revision, DateTimeOffset.UtcNow);
        }, token);
    }

    // Enumerate current assignments cheaply, including old issues newly assigned
    // to this person. Never infer freshness or reassignment of a stored task here.
    internal Task<JiraDiscoveryPage> Discover(Guid? project, JiraAccount expected, int startAt,
        IReadOnlyList<string> excludedStatuses, CancellationToken token)
    {
        if (startAt < 0 || startAt > AssignedMaximumStart || excludedStatuses.Count > 128 || excludedStatuses.Any(id => !JiraStatuses.NumericId(id)))
            throw new ArgumentException("Нужна страница0–10000 и до128 числовых исключённых статусов Jira.");
        var excluded = excludedStatuses.ToHashSet(StringComparer.Ordinal);
        return ReadTasks(project, async (credentials, cancellation) =>
        {
            var account = await PinnedAccount(credentials, expected, cancellation);
            var jql = Uri.EscapeDataString("assignee = currentUser()" + (excluded.Count == 0 ? "" : " AND status NOT IN (" + string.Join(',', excluded.Order(StringComparer.Ordinal)) + ")") + " ORDER BY id ASC");
            using var data = await Get(credentials, $"/rest/api/2/search?jql={jql}&startAt={startAt.ToString(CultureInfo.InvariantCulture)}&maxResults=50&fields=status,assignee", 256 * 1024, cancellation);
            var root = data.RootElement; var maximum = root.GetProperty("maxResults").GetInt32(); var total = root.GetProperty("total").GetInt32();
            var issues = root.GetProperty("issues");
            if (root.GetProperty("startAt").GetInt32() != startAt || maximum is < 1 or > AssignedPageSize || total < 0 ||
                issues.ValueKind != JsonValueKind.Array || issues.GetArrayLength() > maximum) throw TasksShape();
            var ids = new List<string>(); var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var issue in issues.EnumerateArray())
            {
                var id = TaskText(issue, "id", 19); var key = TaskText(issue, "key", 256); var fields = issue.GetProperty("fields");
                if (!IssueId(id) || !keys.Add(key) || ids.Contains(id, StringComparer.Ordinal) ||
                    excluded.Contains(TaskText(fields.GetProperty("status"), "id", 128)) ||
                    TaskText(fields.GetProperty("assignee"), "key", 512) != account.Key) throw TasksShape();
                ids.Add(id);
            }
            var end = checked(startAt + ids.Count);
            if (ids.Count > 0 && end > total || ids.Count == 0 && startAt < total) throw TasksShape();
            return new JiraDiscoveryPage(account, ids, end < total ? end : null, credentials.Revision, DateTimeOffset.UtcNow);
        }, token);
    }

    private async Task<T> ReadTasks<T>(Guid? project, Func<JiraCredentials, CancellationToken, Task<T>> read, CancellationToken token)
    {
        var credentials = settings.Capture(project);
        using var slot = gate.Enter(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try { return await read(credentials, deadline.Token); }
        catch (JiraReadFailure error) when (error.Code == "JiraAccessOrTransport")
        {
            throw new JiraReadFailure("JiraTasksAccess", "Jira не подтвердила чтение задач или аккаунта. Проверьте подключение и доступ к данным; прежние наблюдения не удаляются, перенаправления не выполняются.", error.Status, error.UpstreamStatus);
        }
        catch (JiraReadFailure error) when (error.Code == "JiraSourceCompatibility") { throw TasksShape(); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException) { throw TasksShape(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw TasksUnavailable(); }
        catch (Exception error) when (error is HttpRequestException or IOException) { throw TasksUnavailable(); }
    }

    internal Task<JiraAssignedPage> Tracked(Guid? project, JiraAccount expected, IReadOnlyList<string> ids, CancellationToken token)
    {
        if (ids.Count is < 1 or > AssignedPageSize || ids.Any(id => !IssueId(id)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
            throw new ArgumentException("Порция известных задач должна содержать от 1 до 50 разных числовых ID.");
        return ReadTasks(project, async (credentials, cancellation) =>
        {
            var account = await PinnedAccount(credentials, expected, cancellation);
            var sprint = await SprintField(credentials, cancellation);
            var jql = Uri.EscapeDataString("id in (" + string.Join(',', ids) + ") ORDER BY id ASC");
            using var data = await Get(credentials, $"/rest/api/2/search?jql={jql}&startAt=0&maxResults=50&fields={IssueProjection(sprint)}", 1024 * 1024, cancellation);
            var root = data.RootElement; var total = root.GetProperty("total").GetInt32();
            var maximum = root.GetProperty("maxResults").GetInt32(); var values = root.GetProperty("issues");
            if (root.GetProperty("startAt").GetInt32() != 0 || maximum is < 1 or > AssignedPageSize || total < 0 || total > ids.Count ||
                values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > maximum || values.GetArrayLength() != total) throw TasksShape();
            var issues = values.EnumerateArray().Select(value => AssignedIssue(value, sprint)).ToArray();
            if (issues.Any(item => !ids.Contains(item.Id, StringComparer.Ordinal)) || issues.Select(item => item.Id).Distinct().Count() != issues.Length ||
                issues.Select(item => item.Key).Distinct(StringComparer.Ordinal).Count() != issues.Length) throw TasksShape();
            return new JiraAssignedPage(account, issues, 0, null, total, credentials.Revision, DateTimeOffset.UtcNow);
        }, token);
    }

    private async Task<JiraAccount> PinnedAccount(JiraCredentials credentials, JiraAccount expected, CancellationToken token)
    {
        if (!string.Equals(credentials.Url.AbsoluteUri.TrimEnd('/'), expected.BaseUrl, StringComparison.Ordinal)) throw AccountChanged();
        var account = await AccountCore(credentials, token);
        if (account.Key != expected.Key) throw AccountChanged();
        return account;
    }
    private async Task<JiraAccount> AccountCore(JiraCredentials credentials, CancellationToken token)
    {
        using var data = await Get(credentials, "/rest/api/2/myself", 65536, token);
        var root = data.RootElement;
        if (root.GetProperty("active").ValueKind != JsonValueKind.True) throw TasksShape();
        return new(credentials.Url.AbsoluteUri.TrimEnd('/'), TaskText(root, "key", 512), TaskText(root, "name", 512), TaskText(root, "displayName", 512));
    }
    private static JiraAssignedIssue AssignedIssue(JsonElement root, string? sprint)
    {
        var id = TaskText(root, "id", 19); if (!IssueId(id)) throw TasksShape();
        var fields = sprint is null ? root.GetProperty("fields") : root.GetProperty("versionedRepresentations");
        JsonElement Field(string name) => sprint is null ? fields.GetProperty(name) : fields.GetProperty(name).GetProperty("1");
        var status = Field("status"); var assignee = Field("assignee");
        var updated = Field("updated").GetString() ?? throw TasksShape();
        if (updated.Length > 64) throw TasksShape();
        // Require an explicit upstream offset; never interpret an absent zone as host local time.
        if (updated.Length >= 5 && (updated[^5] is '+' or '-') && updated[^4..].All(char.IsAsciiDigit)) updated = updated.Insert(updated.Length - 2, ":");
        if (!DateTimeOffset.TryParseExact(updated, ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)) throw TasksShape();
        var summary = Field("summary");
        if (summary.ValueKind != JsonValueKind.String || summary.GetString() is not { Length: > 0 and <= 1000 } title || string.IsNullOrWhiteSpace(title) || title.Any(char.IsControl)) throw TasksShape();
        return new(id, TaskText(root, "key", 256), title, TaskText(status, "id", 128), TaskText(status, "name", 512),
            assignee.ValueKind == JsonValueKind.Null ? null : TaskText(assignee, "key", 512),
            assignee.ValueKind == JsonValueKind.Null ? null : TaskText(assignee, "name", 512),
            assignee.ValueKind == JsonValueKind.Null ? null : TaskText(assignee, "displayName", 512), time, ReadIssueSprints(root, sprint));
    }
    private static bool IssueId(string? value) => value is { Length: > 0 and <= 19 } && value[0] != '0' && value.All(char.IsAsciiDigit) && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    private static string TaskText(JsonElement root, string name, int maximum) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.String &&
        node.GetString() is { } value && !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl) ? value : throw TasksShape();
    private static JiraReadFailure AccountChanged() => new("JiraAccountChanged", "Адрес Jira или аккаунт отличаются от начала наблюдения. Новые данные не смешиваются с прежними; восстановите исходное подключение в настройках.", 409);
    private static JiraReadFailure TasksShape() => new("JiraTasksCompatibility", "Jira не подтвердила формат аккаунта, задач или полноту страницы. Ответ не заменяет прежние данные пустым списком; нужна проверка совместимости чтения.", 422);
    private static JiraReadFailure TasksUnavailable() => new("JiraTasksUnavailable", "Чтение задач Jira не подтверждено. Проверьте сеть и сертификат, затем повторите эту порцию; прежние наблюдения сохранены.", 503);
}
