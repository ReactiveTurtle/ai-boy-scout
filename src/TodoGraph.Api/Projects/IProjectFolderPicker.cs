namespace TodoGraph.Api.Projects;

public interface IProjectFolderPicker
{
    Task<string?> PickFolderAsync(CancellationToken cancellationToken);
}
