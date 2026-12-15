namespace TodoGraph.Application.Processes;

public sealed record ProcessVersionDto(int Revision, DateTimeOffset CreatedAt, string Origin, string Summary, string? SessionId);
public sealed record ProcessVersionDocumentDto(ProcessVersionDto Version, string SourceText);
