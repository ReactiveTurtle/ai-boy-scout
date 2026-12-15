using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

// The supported operation and its HTTP contract are host code, never model-generated routes.
public sealed record CreateApplicationHandleRequest(string ExpectedVersion, ApplicationProfile Profile);
public sealed record InvokeApplicationHandleRequest(Guid TaskId);
public sealed record ProjectApplicationHandle(string Name, Guid ProjectId, string Version, string InvokeUrl, ApplicationProfile Profile);

public sealed class ProjectApplicationHandles(TaskApplicationRuntime runtime)
{
    public const string Launch = "launch";

    public ProjectApplicationHandle? Get(Project project)
    {
        var profile = runtime.GetProfile(project);
        return profile.Services.Length == 0 ? null : Describe(project, profile);
    }

    public ProjectApplicationHandle Create(Project project, CreateApplicationHandleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Profile);
        if (request.ExpectedVersion is null) throw new ArgumentException("Передайте expectedVersion текущего профиля.");
        ApplicationProfileStore.Validate(request.Profile);
        if (request.Profile.Services.Length == 0) throw new ArgumentException("Ручке запуска нужен хотя бы один скрипт.");
        return Describe(project, runtime.SaveGeneratedProfile(project, request.ExpectedVersion, request.Profile));
    }

    public void Delete(Project project, string expectedVersion)
    {
        if (string.IsNullOrWhiteSpace(expectedVersion)) throw new ArgumentException("Передайте expectedVersion удаляемой ручки.");
        // Historical scripts stay on disk. Active instances and concurrent changes fence deletion.
        runtime.SaveGeneratedProfile(project, expectedVersion, new ApplicationProfile([]));
    }

    private static ProjectApplicationHandle Describe(Project project, ApplicationProfile profile) =>
        new(Launch, project.Id, profile.Version, $"/api/projects/{project.Id}/application-handles/{Launch}/invoke", profile);
}
