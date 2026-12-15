using System.Text.Json.Serialization;

namespace TodoGraph.Api.Applications;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplicationHttpCheck(Guid Id, string Title, string Service, string? Component, int Port, string Path, int ExpectedStatus, int TimeoutSeconds)
{
    internal string EndpointUrl() => $"http://127.0.0.1:{Port}{Path}";
    public void Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Title) || Title.Length > 120 || string.IsNullOrWhiteSpace(Service) || Service.Length > 120 ||
            Component?.Length > 64 || Port is < 1 or > 65535 || ExpectedStatus is < 200 or > 299 || TimeoutSeconds is < 1 or > 10 || !ValidPath(Path))
            throw new ArgumentException("HTTP-проверке нужны название/сервис, порт 1–65535, путь от / без query/fragment, ожидаемый статус 200–299 и timeout 1–10 с.");
    }
    public static bool ValidPath(string? path) => path is { Length: > 0 and <= 512 } && path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) &&
        !path.Any(c => char.IsControl(c) || c is '?' or '#' or '\\') && Uri.TryCreate("http://127.0.0.1:1234" + path, UriKind.Absolute, out var uri) &&
        uri.Host == "127.0.0.1" && uri.Port == 1234 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CheckApplicationReadiness(long ExpectedPanelRevision, string ExpectedProfileVersion, Guid ExpectedInstanceId);
public sealed record ApplicationHttpObservation(Guid Id, string Title, string Url, string State, int? StatusCode, string? Error, DateTimeOffset ObservedAt);
public sealed record ApplicationReadinessReport(Guid InstanceId, long PanelRevision, string ProfileVersion, string State,
    ApplicationHttpObservation[] Checks, string? Error, DateTimeOffset ObservedAt);
