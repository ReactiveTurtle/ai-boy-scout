using System.Net;

namespace TodoGraph.Api.Applications;

// No network under a SQLite transaction/runtime lock. Only configured GETs against a captured
// managed instance; no redirects, proxy, cookies, credentials, pooled old connection or body storage.
public sealed class ApplicationReadinessService(TaskApplicationRuntime runtime) : IDisposable
{
    private readonly SemaphoreSlim capacity = new(4);
    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        Credentials = null, PreAuthenticate = false, AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.Zero, ConnectTimeout = TimeSpan.FromSeconds(2), MaxResponseHeadersLength = 16 }) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<ApplicationReadinessReport> CheckAsync(TodoGraph.Domain.Projects.Project project, TodoGraph.Domain.Projects.ProjectTask task, string? directory,
        ApplicationPanelStore panels, CheckApplicationReadiness request, CancellationToken token)
    {
        var panel = await panels.ReadAsync(project, token);
        if (panel.Revision != request.ExpectedPanelRevision || panel.ProfileVersion != request.ExpectedProfileVersion)
            throw new InvalidOperationException("Настройка панели или профиль изменились. Перечитайте статус перед HTTP-проверкой.");
        var scope = runtime.CaptureReadiness(project, task, directory, request);
        if (panel.ReadinessUnavailableReason is { } unavailable)
            return new(scope.InstanceId, panel.Revision, scope.ProfileVersion, "Unavailable", [], unavailable, DateTimeOffset.UtcNow);
        var checks = panel.Definition.ResolveChecks(runtime.GetProfile(project));
        var results = await Task.WhenAll(checks.Select(async check =>
        {
            TaskApplicationRuntime.ReadinessTarget? target;
            try { target = runtime.ReadinessTargetFor(scope, check); }
            catch (InvalidOperationException) { return Observation(check, "Superseded", null, "Экземпляр изменился."); }
            if (target is null) return Observation(check, "NotApplicable", null, "Компонент не выбран в этом запуске.");
            if (!runtime.ReadinessOwnsPort(target)) return Observation(check, "Unconfirmed", null, "Порт не подтверждён как принадлежащий сервису этой задачи.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(check.TimeoutSeconds));
            var acquired = false;
            ApplicationHttpObservation result;
            try
            {
                await capacity.WaitAsync(deadline.Token); acquired = true;
                if (!runtime.ReadinessOwnsPort(target)) return Observation(check, "Unconfirmed", null, "Владелец порта изменился до HTTP-запроса.");
                using var message = new HttpRequestMessage(HttpMethod.Get, check.EndpointUrl()); message.Headers.ConnectionClose = true;
                using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                result = Observation(check, (int)response.StatusCode == check.ExpectedStatus ? "Passed" : "Failed", (int)response.StatusCode,
                    (int)response.StatusCode == check.ExpectedStatus ? null : $"Ожидался HTTP {check.ExpectedStatus}; получен HTTP {(int)response.StatusCode}. Redirect не выполняется.");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { result = Observation(check, "TimedOut", null, "Истёк timeout HTTP-проверки."); }
            catch (HttpRequestException) { result = Observation(check, "Failed", null, "Ошибка соединения с HTTP endpoint."); }
            finally { if (acquired) capacity.Release(); }
            return runtime.ReadinessOwnsPort(target) ? result : Observation(check, "Superseded", null, "Экземпляр или владелец порта изменился во время проверки.");
        }));
        var latest = await panels.ReadAsync(project, token);
        if (latest.Revision != panel.Revision || latest.ProfileVersion != panel.ProfileVersion || !runtime.ReadinessCurrent(project, scope))
            return new(scope.InstanceId, panel.Revision, scope.ProfileVersion, "Superseded", results.Select(result => result with { State = "Superseded", Error = "Экземпляр или настройка изменились; результат не относится к текущему запуску." }).ToArray(),
                "Экземпляр или настройка изменились во время HTTP-проверки.", DateTimeOffset.UtcNow);
        var applicable = results.Where(result => result.State != "NotApplicable").ToArray();
        var state = results.Length == 0 ? "NotConfigured" : applicable.Length == 0 ? "NotApplicable" : applicable.All(result => result.State == "Passed") ? "Passed" : "Failed";
        return new(scope.InstanceId, panel.Revision, scope.ProfileVersion, state, results, null, DateTimeOffset.UtcNow);
    }
    private static ApplicationHttpObservation Observation(ApplicationHttpCheck check, string state, int? code, string? error) => new(check.Id, check.Title, check.EndpointUrl(), state, code, error, DateTimeOffset.UtcNow);
    public void Dispose() { http.Dispose(); capacity.Dispose(); }
}
