using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitChangesPlugin;

internal static class ChangesJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { TypeInfoResolver = ChangesJsonContext.Default };
    internal static IResult Result<T>(T value) => Results.Json(value, Options);
}
internal sealed record IndexOutcome(string Directory, string Action, string Path, bool WorkingFilesUnchanged);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ChangeIndex))]
[JsonSerializable(typeof(RefreshChangesSnapshot))]
[JsonSerializable(typeof(SingleCommentReviewRequest))]
[JsonSerializable(typeof(CommentExecutionControl))]
[JsonSerializable(typeof(CommentLineSourceRequest))]
[JsonSerializable(typeof(CommentLineSourceResult))]
[JsonSerializable(typeof(CommentActionRequest))]
[JsonSerializable(typeof(CommentActions))]
[JsonSerializable(typeof(CommentReviewProposal))]
[JsonSerializable(typeof(IndexOutcome))]
[JsonSerializable(typeof(PluginReceipt))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(PluginGitChangesSnapshot))]
[JsonSerializable(typeof(ModuleContracts.GitWorkspaces.GitDiffSnapshot))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
internal partial class ChangesJsonContext : JsonSerializerContext;
