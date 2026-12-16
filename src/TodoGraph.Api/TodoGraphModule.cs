using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.DataProtection;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.Hubs;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Api.Telegram;
using TodoGraph.Api.Vk;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Api.ToolWork;
using TodoGraph.Application.Host;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api;

public static class TodoGraphModule
{
    public static IServiceCollection AddTodoGraphModule(this IServiceCollection services, IConfiguration configuration, string databasePath)
    {
        // Host-owned durable root follows the actual configured database, including
        // owned test hosts. No package identity or installed-code path is inferred here.
        var configuredDataRoot = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        var dataRoot = configuredDataRoot.Exists ? configuredDataRoot.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? configuredDataRoot.FullName : configuredDataRoot.FullName;
        configuration["Plugins:DataDirectory"] ??= Path.Combine(dataRoot, "plugins");
        configuration["Plugins:ImportSnapshotsDirectory"] ??= Path.Combine(dataRoot, "plugin-imports");
        services.AddTodoGraphApplication();
        services.AddScoped<ModuleContracts.Plugins.IPluginProjectContext, Worktrees.PluginProjectContext>();
        services.AddSingleton<ModuleContracts.Plugins.IPluginGitChangesReader, Worktrees.PluginGitChangesReader>();
        services.AddScoped<ModuleContracts.Plugins.IPluginProjectSettings, PluginProjectSettings>();
        services.AddScoped<ProjectAiProfiles>();
        services.AddScoped<ModuleContracts.Plugins.IProjectAiDefaults>(provider => provider.GetRequiredService<ProjectAiProfiles>());
        services.AddScoped<ModuleContracts.Plugins.IPluginAiProfiles>(provider => provider.GetRequiredService<ProjectAiProfiles>());
        services.AddScoped<ModuleContracts.Plugins.IPluginTextAgent, Worktrees.PluginTextAgent>();
        services.AddScoped<ModuleContracts.Plugins.IPluginCommitMessageAgent, Worktrees.PluginTextAgent>();
        services.AddScoped<ModuleContracts.Plugins.IPluginWorktreePlanningAgent, Worktrees.PluginTextAgent>();
        services.AddScoped<ModuleContracts.Sessions.IUserChatContext, Worktrees.UserChatContext>();
        services.AddTodoGraphInfrastructure(databasePath);
        services.AddOptions<OpenCodeServerOptions>()
            .Bind(configuration.GetSection(OpenCodeServerOptions.SectionName))
            .Validate(settings => settings.Port is >= 1 and <= 65535, "OpenCode:Port must be between 1 and 65535.")
            .Validate(settings => settings.RequestTimeoutSeconds > 0, "OpenCode:RequestTimeoutSeconds must be positive.")
            .PostConfigure<ISessionTransport>((settings, transport) => settings.ChatServerAddress = transport.RegisteredAddress)
            .ValidateOnStart();
        services.AddHttpClient<IOpenCodeSessionClient, OpenCodeSessionClient>().ConfigurePrimaryHttpMessageHandler(CreateSessionProtocolHandler);
        services.AddHttpClient<ITextAgentSessions, OpenCodeTextAgentSessions>().ConfigurePrimaryHttpMessageHandler(CreateSessionProtocolHandler);
        services.AddHttpClient<IProcessRefreshClient, OpenCodeProcessRefreshClient>().ConfigurePrimaryHttpMessageHandler(CreateSessionProtocolHandler);
        services.AddScoped<ProcessRunRefresher>();
        services.AddSingleton(new MaterialSnapshotStore(Path.Combine(Path.GetDirectoryName(databasePath)!, "material-snapshots")));
        services.AddScoped<TaskMaterialsReader>();
        services.AddScoped<TaskMaterialsService>();
        services.AddScoped<MaterialSnapshotCollector>();
        services.AddScoped<MaterialArchiveCoordinator>();
        services.AddTaskMaterialsOpenCode();
        services.AddHostedService<MaterialSnapshotWorker>();
        services.AddHttpClient<ArchivedSessionCleaner>().ConfigurePrimaryHttpMessageHandler(CreateSessionProtocolHandler);
        services.AddScoped<SelfImprovementRetirement>();
        services.AddHostedService<ProcessRefreshWorker>();
        services.AddScoped<OpenCodeInboxCoordinator>();
        services.AddSingleton<OpenCodeInboxState>();
        services.AddSingleton<ProcessRunCancellation>();
        services.AddHostedService<AInboxWorkflowWorker>();
        services.AddSingleton<TaskSupplementGate>();
        services.AddScoped<TaskSupplementService>();
        services.AddScoped<TodoGraph.Api.Development.DevelopmentAssignmentStore>();
        services.AddSingleton<TodoGraph.Api.Development.DevelopmentWorktreeGate>();
        services.AddSingleton<TodoGraph.Api.Development.DevelopmentExecutionAccess>();
        services.AddSingleton<TodoGraph.Api.Development.IDevelopmentExecutorAgent, TodoGraph.Api.Development.DevelopmentExecutorAgent>();
        services.AddSingleton<TodoGraph.Api.Development.DevelopmentAssignmentDriver>();
        services.AddScoped<TodoGraph.Api.Development.PluginApprovedAssignmentAdmission>();
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopStore>();
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopOwners>();
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopPluginCatalog>();
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopAccess>();
        services.AddSingleton<TodoGraph.Api.Workshop.IWorkshopAuthoring, TodoGraph.Api.Workshop.WorkshopAuthoring>();
        services.AddSingleton<TodoGraph.Api.Workshop.IWorkshopDeploymentAdmission>(new TodoGraph.Api.Workshop.WorkshopDeploymentAdmission(
            (_, _, _) => throw new TodoGraph.Api.Workshop.WorkshopAccessNotReadyException("Host не подключил защиту мастерской при обновлении. Поручение сохранено, prompt не отправлен. Нужны AppHost и настроенный Recovery:VerificationWrapper; можно остановить ожидание.")));
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopAttention>();
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopSetup>();
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopIntegration>();
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopService>();
        services.AddScoped<TodoGraph.Api.Workshop.WorkshopGuard>();
        services.AddScoped<ModuleContracts.Plugins.IPluginApprovedAssignments>(provider => provider.GetRequiredService<TodoGraph.Api.Development.PluginApprovedAssignmentAdmission>());
        services.AddScoped<ModuleContracts.Plugins.IDevelopmentDialog, TodoGraph.Api.Development.DevelopmentDialogGateway>();
        services.AddSingleton<TodoGraph.Api.Development.DevelopmentDialogCoordinator>();
        services.AddScoped<TodoGraph.Api.FileComments.TaskFileCommentService>();
        services.AddScoped<TodoGraph.Api.FileComments.TaskFileReviewService>();
        services.AddScoped<TodoGraph.Api.Worktrees.RepositoryWorkspaceService>();
        services.AddSingleton<ITaskSupplementAgent, TaskSupplementAgent>();
        services.AddSingleton<TaskSupplementCoordinator>();
        services.AddHostedService<TaskSupplementWorker>();
        services.AddSingleton<TaskObservationGate>();
        services.AddScoped<TaskObservationService>();
        services.AddSingleton<ITaskObservationAgent, TaskObservationAgent>();
        services.AddSingleton<TaskObservationCoordinator>();
        services.AddHostedService<TaskObservationWorker>();
        services.AddScoped<TaskAnalysisQueue>();
        services.AddScoped<TaskAnalysisContinuation>();
        services.AddSingleton<TaskAnalysisPolicy>();
        services.AddSingleton<TaskAnalysisProjection>();
        services.AddSingleton<TaskAnalysisPacketAgent>();
        services.AddSingleton<TaskAnalysisCumulative>();
        services.AddSingleton<TaskAnalysisRangeRunner>();
        services.AddSingleton<TaskAnalysisNavigationMaterials>();
        services.AddSingleton<TaskAnalysisNavigationRunner>();
        services.AddScoped<TaskAnalysisRangeControl>();
        services.AddScoped<TaskAnalysisControl>();
        services.AddScoped<TaskAnalysisScheduler>();
        services.AddHostedService<TaskAnalysisSchedulerWorker>();
        services.AddSingleton<ITaskAnalysisAgent, OpenCodeTaskAnalysisAgent>();
        services.AddSingleton<TaskAnalysisRunner>();
        services.AddHostedService<TaskAnalysisWorker>();
        services.AddScoped<ToolWorkService>();
        services.AddScoped<TodoGraph.Api.StageAutomation.StageAutomationStore>();
        services.AddScoped<ApplicationPanelStore>();
        services.AddSingleton<ApplicationReadinessService>();
        services.AddSingleton<TodoGraph.Api.StageAutomation.StageAutomationRunner>();
        services.AddSingleton<ToolWorkDriver>();
        services.AddScoped<RuleReviewService>();
        services.AddSingleton<IRuleReviewAgent, OpenCodeRuleReviewAgent>();
        services.AddSingleton<RuleReviewRunner>();
        services.AddHostedService<RuleReviewWorker>();
        services.AddScoped<RuleCollectionService>();
        services.AddScoped<StageRuleCheckService>();
        services.AddScoped<StageRuleCheckMaterials>();
        services.AddScoped<StageRuleCheckAttempts>();
        services.AddScoped<StageRuleDispatch>();
        services.AddScoped<StageRuleReportValidations>();
        services.AddScoped<StageRuleDecisionService>();
        services.AddScoped<StageRuleAssessmentService>();
        services.AddScoped<StageRuleFixClaimService>();
        services.AddScoped<StageRuleFindingRecheckMaterials>();
        services.AddScoped<StageRuleFindingRecheckJobs>();
        services.AddScoped<StageRuleFindingRecheckDispatch>();
        services.AddSingleton<IStageRuleFindingRechecker, OpenCodeStageRuleFindingRechecker>();
        services.AddSingleton<StageRuleFindingRecheckRunner>();
        services.AddHostedService<StageRuleFindingRecheckWorker>();
        services.AddSingleton<IStageRuleChecker, OpenCodeStageRuleChecker>();
        services.AddSingleton<StageRuleCheckerRunner>();
        services.AddHostedService<StageRuleCheckerWorker>();
        services.AddSingleton<IRuleCollectionAgent, OpenCodeRuleCollectionAgent>();
        services.AddSingleton<RuleCollectionRunner>();
        services.AddHostedService<RuleCollectionWorker>();
        services.AddScoped<ProcessRunStopper>();
        services.AddHostedService<OpenCodeInboxWorker>();
        services.AddDataProtection().SetApplicationName("TodoGraph");
        services.AddSingleton<TelegramGate>();
        services.AddHttpClient<TelegramBotClient>(client => client.Timeout = TimeSpan.FromSeconds(15)).RemoveAllLoggers();
        services.AddScoped<TelegramTokenProtector>();
        services.AddScoped<TelegramInboxNotifier>();
        services.AddScoped<TelegramInboxReplies>();
        services.AddScoped<TelegramResolutionSync>();
        // Telegram is owned by AInbox.
        services.AddSingleton<VkGate>();
        services.AddHttpClient<VkBotClient>(client => client.Timeout = TimeSpan.FromSeconds(15)).RemoveAllLoggers();
        services.AddScoped<VkTokenProtector>();
        services.AddScoped<VkInboxNotifier>();
        services.AddScoped<VkInboxReplies>();
        services.AddScoped<VkResolutionSync>();
        services.AddHostedService<VkInboxWorker>();
        services.AddHostedService<OpenCodeProcessRunWorker>();
        services.AddHostedService<OpenCodeSessionCleanupWorker>();
        services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
        services.AddSingleton(new ApplicationProfileStore(Path.Combine(Path.GetDirectoryName(databasePath)!, "application-profiles")));
        services.AddSingleton<ApplicationLaunchBindings>();
        services.AddSingleton<ApplicationLaunchAttempts>();
        services.AddSingleton<ModuleContracts.Applications.IPluginRestartApplicationAdmission, ApplicationRestartAdmission>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ApplicationLaunchRecovery>();
        services.AddHostedService<ApplicationLaunchRecoveryWorker>();
        services.AddScoped<ModuleContracts.Applications.IApplicationCommandAdmission, ApplicationCommandAdmission>();
        services.AddScoped<ModuleContracts.Applications.IWorktreeMutationAdmission, TodoGraph.Api.Worktrees.WorktreeMutationAdmission>();
        services.AddScoped<WorktreeApplicationLaunch>();
        services.AddSingleton<WorktreeLaunchIndicators>();
        // Real hosts always require the authoritative DB binding. File-only legacy test fixtures have no routing DB.
        services.AddSingleton(provider => new TaskApplicationRuntime(provider.GetRequiredService<ApplicationProfileStore>(),
            provider.GetRequiredService<ApplicationLaunchBindings>(),
            provider.GetRequiredService<ModuleContracts.Applications.IApplicationLaunchProviders>(),
            provider.GetRequiredService<ApplicationLaunchAttempts>()));
        services.AddSingleton<ProjectApplicationHandles>();
        services.AddHostedService(provider => provider.GetRequiredService<TaskApplicationRuntime>());
        services.AddSignalR();
        return services;
    }

    public static async Task InitializeTodoGraphModuleAsync(this IServiceProvider services, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await scope.ServiceProvider.GetRequiredService<SelfImprovementRetirement>().RemoveAsync(token);
        await db.Database.MigrateAsync(token);
        await BuiltInDefaultProcessSeeder.SeedAsync(db);
    }

    public static IEndpointRouteBuilder MapTodoGraphModule(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapWorkshopEndpoints();
        endpoints.MapProjectEndpoints();
        endpoints.MapApplicationEndpoints();
        endpoints.MapStageAutomationEndpoints();
        endpoints.MapTaskGitEndpoints();
        endpoints.MapRepositoryGitEndpoints();
        endpoints.MapRepositoryReviewEndpoints();
        endpoints.MapRepositoryWorkspaceEndpoints();
        endpoints.MapTaskGitRegistryEndpoints();
        endpoints.MapTaskGitCreationEndpoints();
        endpoints.MapTaskFileCommentEndpoints();
        endpoints.MapProcessEndpoints();
        endpoints.MapProcessRunEndpoints();
        endpoints.MapTaskSupplementEndpoints();
        endpoints.MapTaskObservationEndpoints();
        endpoints.MapTaskAnalysisEndpoints();
        endpoints.MapToolWorkEndpoints();
        endpoints.MapRuleReviewEndpoints();
        endpoints.MapRuleCollectionEndpoints();
        endpoints.MapStageRuleCheckEndpoints();
        endpoints.MapTaskMaterialsEndpoints();
        endpoints.MapOpenCodeEndpoints();
        endpoints.MapInboxEndpoints();
        endpoints.MapProcessInboxEndpoints();
        endpoints.MapManualRouteEndpoints();
        endpoints.MapGitLabReviewEndpoints();
        endpoints.MapHub<ProjectHub>("/hubs/projects");
        return endpoints;
    }

    private static HttpMessageHandler CreateSessionProtocolHandler(IServiceProvider services) =>
        services.GetRequiredService<ISessionTransport>().CreateProtocolHandler();
}
