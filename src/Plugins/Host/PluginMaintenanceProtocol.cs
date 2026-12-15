using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoGraph.Plugins.Host;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PluginMaintenanceRequest(string Action, string Catalog, string? PluginId = null, Guid OperationId = default,
    string? ExpectedVersion = null, string? PreviousPackagePath = null, string? PackagePath = null,
    string? PreviousHash = null, string? PackageHash = null, string? SessionId = null,
    string? SecondPluginId = null, string? SecondExpectedVersion = null);

internal sealed record PluginMaintenanceReply(string State, string Catalog, int HostProcessId, string Message,
    string? PluginId = null, Guid? OperationId = null, string? Phase = null, string? JournalPath = null,
    string? RuntimeState = null, string? RuntimeVersion = null, WorkspaceQueueWait? Queue = null, bool RestartRequired = false, int Protocol = 1);

internal static class PluginMaintenanceProtocol
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    internal static string PipeName(string catalog)
    {
        var identity = Path.GetFullPath(catalog).TrimEnd(Path.DirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) identity = identity.ToUpperInvariant();
        return "todograph-plugin-maintenance-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
    internal static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        var size = new byte[4]; await stream.ReadExactlyAsync(size, token); var length = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (length is < 2 or > 65536) throw new InvalidDataException("Maintenance frame exceeds the bounded protocol.");
        var bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, token);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Empty maintenance frame.");
    }
    internal static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > 65536) throw new InvalidDataException("Maintenance response exceeds the bounded protocol.");
        var size = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(size, bytes.Length);
        await stream.WriteAsync(size, token); await stream.WriteAsync(bytes, token); await stream.FlushAsync(token);
    }
    internal static void Save<T>(string file, T value)
    {
        PluginCatalog.DemandPlain(file); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        { JsonSerializer.Serialize(stream, value, Json); stream.Flush(flushToDisk: true); }
        if (File.Exists(file)) File.Replace(temporary, file, null); else File.Move(temporary, file);
    }
}
