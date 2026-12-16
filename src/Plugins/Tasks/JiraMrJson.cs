using System.Text.Json.Serialization;

namespace TodoGraph.TasksPlugin;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = false)]
[JsonSerializable(typeof(JiraMrLinks))]
[JsonSerializable(typeof(JiraMrCandidates))]
[JsonSerializable(typeof(JiraMrVerification))]
internal partial class JiraMrJson : JsonSerializerContext;
