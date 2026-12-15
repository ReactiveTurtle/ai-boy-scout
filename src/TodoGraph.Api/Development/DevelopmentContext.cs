using System.Security.Cryptography;
using System.Text.Json;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Api.ToolWork;

namespace TodoGraph.Api.Development;

public static class DevelopmentContext
{
    public static string Revision(IProcessWorkContext owner, ProcessRun? run, bool stage) => stage && run is not null
        ? ToolWorkService.Revision(owner, run)
        : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { owner.Id, owner.Description, owner.InitialDescription, owner.WorktreePath, owner.ParentBranch, owner.IsArchived })));

    public static string Directory(IProcessWorkContext owner, ProcessRun? run, string repository) =>
        run?.CurrentStageExecutionId is { } execution ? run.DirectoryForExecution(execution, repository)
        : owner.WorktreePath ?? repository;
}
