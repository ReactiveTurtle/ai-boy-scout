using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

/// <summary>
/// An authenticated connection to the user's native v2 service. Discovery is read-only:
/// TodoGraph does not own the shared process and must not stop or replace it.
/// </summary>
public sealed class OpenCodeSharedServiceConnection : INativeSessionConnection
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private OpenCodeSharedServiceConnection(HttpClient client, string version, int processId)
    {
        Client = client;
        Version = version;
        ProcessId = processId;
    }

    public HttpClient Client { get; }
    public string Version { get; }
    public int ProcessId { get; }

    public static string RegistrationPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_STATE_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state"),
        "opencode", "service.json");

    public static Uri RegisteredAddress()
    {
        var registration = ReadRegistrationAsync(RegistrationPath, CancellationToken.None).GetAwaiter().GetResult();
        return Address(registration);
    }

    private static Uri Address(Registration registration)
    {
        if (registration.Pid <= 0 ||
            registration.Version is { } version && !IsV2(version) ||
            !Uri.TryCreate(registration.Url, UriKind.Absolute, out var address) ||
            address.Scheme != Uri.UriSchemeHttp || !address.IsLoopback ||
            address.UserInfo.Length != 0 || address.AbsolutePath != "/" ||
            address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new InvalidOperationException("OpenCode shared-service registration is invalid or is not v2.");
        return address;
    }

    public static async Task<OpenCodeSharedServiceConnection> ConnectAsync(
        string registrationPath, CancellationToken cancellationToken)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probe.CancelAfter(TimeSpan.FromSeconds(5));
        var registration = await ReadRegistrationAsync(registrationPath, probe.Token);
        var address = Address(registration);

        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
        }) { BaseAddress = address };
        try
        {
            if (registration.Password is { } password)
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                    "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password)));

            using var response = await client.GetAsync("api/info", probe.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("OpenCode shared service did not pass its authenticated readiness check.");
            ServerInfo? info;
            try
            {
                info = await response.Content.ReadFromJsonAsync<ServerInfo>(Json, probe.Token);
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("OpenCode shared service returned invalid server information.");
            }
            if (info is null || !IsV2(info.Version) || info.Pid != registration.Pid ||
                registration.Version is not null && registration.Version != info.Version)
                throw new InvalidOperationException("OpenCode shared-service identity or version does not match its registration.");

            // Do not hand out credentials from a registration replaced during the HTTP probe.
            var current = await ReadRegistrationAsync(registrationPath, probe.Token);
            if (current.Id != registration.Id || current.Pid != registration.Pid ||
                current.Url != registration.Url || current.Version != registration.Version ||
                current.Password != registration.Password)
                throw new InvalidOperationException("OpenCode shared-service registration changed during discovery; reconnect.");

            return new OpenCodeSharedServiceConnection(client, info.Version!, info.Pid);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static bool IsV2(string? version) =>
        System.Version.TryParse(version, out var parsed) && parsed.Major == 2;

    private static async Task<Registration> ReadRegistrationAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<Registration>(stream, Json, cancellationToken) ??
                throw new InvalidOperationException("OpenCode shared-service registration is empty.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // Neither the private registration content nor authentication belongs in diagnostics.
            throw new InvalidOperationException("OpenCode shared-service registration is unavailable or malformed. Start OpenCode v2 and reconnect.");
        }
    }

    public void Dispose() => Client.Dispose();

    private sealed class Registration
    {
        public string? Id { get; init; }
        public string? Version { get; init; }
        public string? Url { get; init; }
        public int Pid { get; init; }
        public string? Password { get; init; }
    }

    private sealed class ServerInfo
    {
        public string? Version { get; init; }
        public int Pid { get; init; }
    }
}
