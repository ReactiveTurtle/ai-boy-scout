using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TodoGraph.TasksPlugin;

internal sealed class TasksKeyOptions(TaskStore store, ILoggerFactory logs) : IConfigureOptions<KeyManagementOptions>
{
    public void Configure(KeyManagementOptions options)
    {
        var root = Path.Combine(store.Root, "keys"); TaskStore.Plain(root);
        options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(root), logs);
        options.AutoGenerateKeys = OperatingSystem.IsWindows();
        if (OperatingSystem.IsWindows()) options.XmlEncryptor = new DpapiXmlEncryptor(false, logs);
    }
}

internal sealed class JiraSettings(TaskStore store, IConfiguration configuration, IDataProtectionProvider protection, HttpClient http, JiraReadGate gate)
{
    private IDataProtector Protector => protection.CreateProtector("TodoGraph.Tasks.JiraToken.v1");
    private string? EnvironmentToken => configuration["JIRA_TOKEN"] is { Length: > 0 } token ? token : null;
    internal JiraView Read(Guid? project) => store.Read(project, state => View(state.Jira));
    internal JiraCredentials Capture(Guid? project)
    {
        var config = store.Read(project, state => state.Jira); var view = View(config); var url = BaseUrl(view.BaseUrl);
        string? secret;
        try { secret = config?.ProtectedToken is { } saved ? Protector.Unprotect(saved) : EnvironmentToken; }
        catch (System.Security.Cryptography.CryptographicException) { throw new JiraReadFailure("JiraTokenUnavailable", "Не удалось расшифровать token. Откройте подключение Jira и введите его заново; сохранённые данные не удаляются.", 409); }
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 8192 || secret.Any(char.IsControl)) throw new JiraReadFailure("JiraTokenUnavailable", "Сначала настройте подключение Jira и сохраните корректный token. Его значение не передаётся в браузер.", 409);
        return new(url, secret, view.Revision);
    }
    private JiraView View(JiraConfig? config) => new(config?.BaseUrl ?? configuration["JIRA_BASE_URL"] ?? "", config?.ProtectedToken is not null || EnvironmentToken is not null,
        config is not null ? "plugin" : string.IsNullOrWhiteSpace(configuration["JIRA_BASE_URL"]) ? "unset" : "environment",
        config?.ProtectedToken is not null ? "plugin" : EnvironmentToken is not null ? "environment" : "unset", config?.Revision ?? 0, OperatingSystem.IsWindows(), DateTimeOffset.UtcNow, config?.SetupCompleted ?? false, config?.SourceUrl);
    internal TaskReceipt Save(Guid? project, SaveJira input)
    {
        var url = BaseUrl(input.BaseUrl).AbsoluteUri.TrimEnd('/');
        if (input.Token is not null && (string.IsNullOrWhiteSpace(input.Token) || input.Token.Length > 8192 || input.Token.Any(char.IsControl)))
            throw new ArgumentException("Укажите персональный токен до 8192 символов без переводов строк. Пустое поле оставляет прежний токен.");
        if (input.Token is not null && !OperatingSystem.IsWindows()) throw new InvalidOperationException("Защищённое сохранение токена требует Windows DPAPI. На этом host используйте JIRA_TOKEN в окружении; незашифрованного fallback нет.");
        var digest = TaskStore.Digest(JsonSerializer.Serialize(input, TaskJson.Default.SaveJira));
        return store.Change(project, state =>
        {
            if (TaskStore.Prior(state, input.RequestId, "jira", digest) is { } prior) return (state, TaskStore.View(prior));
            if ((state.Jira?.Revision ?? 0) != input.ExpectedRevision) throw new InvalidOperationException("Настройки Jira изменились. Перечитайте их; введённый токен не отправлен повторно.");
            var protectedToken = input.Token is null ? state.Jira?.ProtectedToken : Protector.Protect(input.Token);
            var config = new JiraConfig(url, protectedToken, input.ExpectedRevision + 1, state.Jira?.SetupCompleted ?? false, state.Jira?.SourceUrl);
            var receipt = new Receipt(input.RequestId, "jira", digest, null, config.Revision);
            return (state with { Jira = config, Receipts = [.. state.Receipts, receipt] }, TaskStore.View(receipt));
        });
    }
    internal async Task<TaskReceipt> SaveSetup(Guid? project, SaveJiraSetup input, JiraSource source, CancellationToken token)
    {
        var digest = TaskStore.Digest(JsonSerializer.Serialize(input, TaskJson.Default.SaveJiraSetup));
        var prior = store.Read(project, state => TaskStore.Prior(state, input.RequestId, "setup", digest));
        if (prior is not null) return TaskStore.View(prior);
        var before = Read(project);
        if (before.Revision != input.ExpectedRevision) throw new InvalidOperationException("Настройки Jira изменились. Перечитайте их перед сохранением источника.");
        var filter = await source.Filter(project, input.SourceUrl, token);
        var sprints = await source.Sprints(project, filter.SourceUrl, 0, token);
        if (filter.ConnectionRevision != input.ExpectedRevision || sprints.ConnectionRevision != input.ExpectedRevision)
            throw new InvalidOperationException("Подключение изменилось во время проверки источника. Завершение настройки не сохранено.");
        token.ThrowIfCancellationRequested();
        return store.Change(project, state =>
        {
            if (TaskStore.Prior(state, input.RequestId, "setup", digest) is { } existing) return (state, TaskStore.View(existing));
            if ((state.Jira?.Revision ?? 0) != input.ExpectedRevision) throw new InvalidOperationException("Настройки Jira изменились. Завершение настройки не сохранено.");
            var config = new JiraConfig(BaseUrl(before.BaseUrl).AbsoluteUri.TrimEnd('/'), state.Jira?.ProtectedToken, input.ExpectedRevision + 1, true, filter.SourceUrl);
            var receipt = new Receipt(input.RequestId, "setup", digest, null, config.Revision);
            return (state with { Jira = config, Receipts = [.. state.Receipts, receipt] }, TaskStore.View(receipt));
        });
    }
    internal async Task<JiraCheck> Check(Guid? project, CancellationToken token)
    {
        var config = store.Read(project, state => state.Jira); var view = View(config);
        Uri url;
        try { url = BaseUrl(view.BaseUrl); }
        catch (ArgumentException) { return new(false, "Сначала укажите и сохраните JIRA_BASE_URL.", null, null, view.Revision); }
        string? secret;
        try { secret = config?.ProtectedToken is { } saved ? Protector.Unprotect(saved) : EnvironmentToken; }
        catch (System.Security.Cryptography.CryptographicException) { return new(false, "Сохранённый токен не удалось расшифровать. Введите его заново или восстановите ключи этого плагина; прежние данные не удалены.", null, null, view.Revision); }
        if (secret is null) return new(false, "Введите JIRA_TOKEN и сохраните настройки. Токен не передаётся в браузер.", null, null, view.Revision);
        if (secret.Length > 8192 || string.IsNullOrWhiteSpace(secret) || secret.Any(char.IsControl)) return new(false, "Проверьте формат JIRA_TOKEN в настройках или окружении. Его значение не выводится.", null, null, view.Revision);
        using var slot = gate.Enter(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url.AbsoluteUri.TrimEnd('/') + "/rest/api/2/myself"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            request.Headers.Accept.Add(new("application/json"));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode) return new(false, response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                ? "Jira отклонила Bearer-токен. Проверьте персональный токен и его доступ. Jira Cloud Basic/email этим подключением не поддерживается."
                : "Jira вернула HTTP " + (int)response.StatusCode + ". Проверьте адрес и доступ; перенаправления не выполняются.", null, null, view.Revision);
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token); using var bytes = new MemoryStream(); var buffer = new byte[4096]; int size;
            while ((size = await stream.ReadAsync(buffer, deadline.Token)) > 0) { if (bytes.Length + size > 65536) throw new IOException(); await bytes.WriteAsync(buffer.AsMemory(0, size), deadline.Token); }
            using var data = JsonDocument.Parse(bytes.ToArray());
            if (data.RootElement.ValueKind != JsonValueKind.Object) return new(false, "Jira вернула неожиданный формат пользователя. Проверьте адрес подключения.", null, null, view.Revision);
            var name = data.RootElement.TryGetProperty("displayName", out var display) && display.ValueKind == JsonValueKind.String ? display.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 512) return new(false, "Ответ Jira не содержит ожидаемого пользователя. Проверьте BASE_URL и тип авторизации.", null, null, view.Revision);
            return new(true, "Подключение подтверждено. Импорт спринта и автоматическое исследование ещё не включены.", name, DateTimeOffset.UtcNow, view.Revision);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException || error is OperationCanceledException && !token.IsCancellationRequested)
        { return new(false, "Подключение не подтверждено. Проверьте сеть, HTTPS-сертификат и адрес Jira, затем повторите проверку.", null, null, view.Revision); }
    }
    private static Uri BaseUrl(string? value)
    {
        if (value is null || value.Length > 2048 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback))
            throw new ArgumentException("JIRA_BASE_URL должен быть HTTPS-адресом без пароля, query и fragment. HTTP допустим только для локального тестового сервера.");
        return uri;
    }
}
