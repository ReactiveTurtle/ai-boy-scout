using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using ModuleContracts.GitWorkspaces;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitCommitPlugin;

internal static class CommitJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CommitJsonContext.Default };
    internal static IResult Result<T>(T value, int status = 200) => Results.Json(value, Options, statusCode: status);
}

internal sealed record CommitState(string Token, string? Head, string? Branch, GitDiffSnapshot Staged, GitDiffSnapshot Unstaged, string? AllToken, string? AllUnavailable);
internal sealed record CommitProposal(Guid RequestId, string Message, string Token, bool ProposalOnly);
internal sealed record CommitOutcome(string Directory, string Head, string Tree, bool LocalOnly, bool Pushed);
internal sealed record CommitAllOutcome(string Directory, string Head, string Tree, string Message, string Scope, bool LocalOnly, bool Pushed);
internal sealed record PushOptions(string? Branch, string? Head, string[] Remotes, string? Unavailable);
internal sealed record PushOutcome(string Directory, string Remote, string Url, string Branch, string Head, bool Pushed, bool UpstreamChanged, int Count);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(Suggest))]
[JsonSerializable(typeof(Commit))]
[JsonSerializable(typeof(CommitAll))]
[JsonSerializable(typeof(Push))]
[JsonSerializable(typeof(CommitState))]
[JsonSerializable(typeof(CommitProposal))]
[JsonSerializable(typeof(CommitOutcome))]
[JsonSerializable(typeof(CommitAllOutcome))]
[JsonSerializable(typeof(PushOptions))]
[JsonSerializable(typeof(PushOutcome))]
[JsonSerializable(typeof(PushPreview))]
[JsonSerializable(typeof(ParentCounts))]
[JsonSerializable(typeof(LocalCount))]
[JsonSerializable(typeof(PluginReceipt))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
internal partial class CommitJsonContext : JsonSerializerContext;
