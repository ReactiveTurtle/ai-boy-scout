using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed record TaskAnalysisSharedOrigin(int FileId, Guid SnapshotId, string Path, string SourceSha256, int Offset, int End);

/// <summary>Analysis-scoped, exact sharing. Original occurrence rows stay separate; no model summaries here.</summary>
public sealed class TaskAnalysisSharedProjection
{
    public const string Format = "shared-records-v3";
    private sealed record Block(string Node, TaskAnalysisSharedOrigin Origin);
    private readonly Dictionary<string, Block> blocks = new(StringComparer.Ordinal);
    public int SharedBlocks { get; private set; }
    public static readonly JsonSerializerOptions Json = new(TaskAnalysisEvidence.Json)
        { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Add(TaskAnalysisFileRecord file, string compact)
    {
        var output = new StringBuilder();
        const string prefix = "{\"format\":\"" + TaskAnalysisCompactProjection.Format + "\"";
        foreach (var original in compact.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!original.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException("Неизвестная версия исходной структурной очереди.");
            var line = "{\"format\":\"" + Format + "\"" + original[prefix.Length..];
            using var parsed = JsonDocument.Parse(line); var row = parsed.RootElement;
            if (row.GetProperty("kind").GetString() == "block")
            {
                var id = row.GetProperty("id").GetString()!; var node = row.GetProperty("node").GetRawText();
                if (Hash(node) != id) throw new InvalidDataException("SHA общего блока не совпадает с содержимым.");
                if (blocks.TryGetValue(id, out var canonical))
                {
                    if (canonical.Node != node) throw new InvalidDataException("Коллизия общего блока; данные не объединены.");
                    var start = line.Length - node.Length - 1;
                    if (line.Substring(start, node.Length) != node) throw new InvalidDataException("Неизвестный layout структурного блока.");
                    var alias = line[..start] + JsonSerializer.Serialize(new object[] { "shared-ref", id, canonical.Origin }, Json) + "}";
                    if (alias.Length < line.Length)
                    {
                        if (alias[..start] + canonical.Node + "}" != line) throw new InvalidDataException("Не удалось точно восстановить исходную occurrence.");
                        line = alias; SharedBlocks++;
                    }
                }
                else blocks.Add(id, new(node, new(file.FileId, file.SnapshotId, file.Path, file.Sha256, output.Length, output.Length + line.Length + 1)));
            }
            output.Append(line).Append('\n');
        }
        return output.ToString();
    }

    public static TaskAnalysisSharedOrigin? Origin(JsonElement row) => row.GetProperty("kind").GetString() == "block" &&
        row.GetProperty("node") is var node && node.ValueKind == JsonValueKind.Array && node[0].GetString() == "shared-ref"
        ? node[2].Deserialize<TaskAnalysisSharedOrigin>(TaskAnalysisEvidence.Json) : null;

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
