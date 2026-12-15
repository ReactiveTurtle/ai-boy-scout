namespace TodoGraph.Api.OpenCode;

public sealed record OpenCodeModelOption(string Id, string ProviderId, string Name, IReadOnlyList<string> Variants);
