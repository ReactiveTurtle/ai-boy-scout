using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Application.Projects.Commands;
using TodoGraph.Application.Projects.Queries;
using TodoGraph.Application.Processes;
using TodoGraph.Application.GitLab;

namespace TodoGraph.Application.Host;

public static class DependencyInjection
{
    public static IServiceCollection AddTodoGraphApplication(this IServiceCollection services)
    {
        services.AddScoped<CreateProjectCommandHandler>();
        services.AddScoped<CreateProjectTaskCommandHandler>();
        services.AddScoped<ListProjectsQueryHandler>();
        services.AddScoped<ListProjectTasksQueryHandler>();
        services.AddScoped<GetProjectTaskImageQueryHandler>();
        services.AddScoped<ListArchivedProjectTasksQueryHandler>();
        services.AddScoped<SetProjectTaskArchiveCommandHandler>();
        services.AddScoped<UpdateProjectTaskDescriptionCommandHandler>();
        services.AddScoped<GetProjectTaskQueryHandler>();
        services.AddScoped<ProcessCatalogHandler>();
        services.AddScoped<ArtifactReviewHandler>();
        services.AddScoped<ProcessRunHandler>();
        services.AddScoped<ProcessRunHandler>();
        services.AddScoped<GitLabReviewHandler>();
        return services;
    }
}
