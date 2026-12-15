namespace BoyScout.Mcp;

// Logical request context, not a filesystem handle. The process must not keep
// the caller's worktree as its OS CWD merely to remember the default project.
public sealed record McpProjectContext(string Directory, bool Shared = false)
{
    private const string SharedProjectError =
        "Shared Boy Scout MCP requires an explicit absolute project path. Pass the caller's project in the project argument; do not use the server working directory.";

    public string ResolveForAdd(string? project)
    {
        if (project is null && !Shared)
        {
            return Directory;
        }

        return Resolve(project);
    }

    public string Resolve(string? project)
    {
        if (Shared && (string.IsNullOrWhiteSpace(project) || !Path.IsPathFullyQualified(project)))
        {
            throw new ArgumentException(SharedProjectError, nameof(project));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        return Path.GetFullPath(project, Directory);
    }
}
