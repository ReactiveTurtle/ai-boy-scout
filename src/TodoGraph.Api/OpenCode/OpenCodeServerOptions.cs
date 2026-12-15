namespace TodoGraph.Api.OpenCode;

public sealed class OpenCodeServerOptions
{
    public OpenCodeServerOptions() => ChatServerAddress = () => BaseUri;
    public const string SectionName = "OpenCode";

    public int Port { get; set; } = 4096;
    public int RequestTimeoutSeconds { get; set; } = 600;

    public Uri BaseUri => new($"http://127.0.0.1:{Port}");

    // Runtime URL discovery is separate from the logical HTTP operation address.
    // Production registers shared-service discovery; fixture clients keep their own address.
    public Func<Uri> ChatServerAddress { get; set; }
}
