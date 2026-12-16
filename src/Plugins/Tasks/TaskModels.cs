using System.Text.Json.Serialization;

namespace TodoGraph.TasksPlugin;

public sealed record WorktreeLink(string PluginId, string Directory, string? Branch, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ProjectId = null);
public sealed record TaskItem(Guid Id, string Title, string Description, WorktreeLink? Worktree, int Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
internal sealed record JiraConfig(string BaseUrl, string? ProtectedToken, int Revision, bool SetupCompleted = false, string? SourceUrl = null);
internal sealed record Receipt(Guid RequestId, string Kind, string Digest, TaskItem? Task, int? SettingsRevision, int? MonitorRevision = null, int? StatusRevision = null, JiraWorktreeLink? JiraWorktree = null, Guid? NativeProjectId = null);
internal sealed record ProjectState(List<TaskItem> Items, JiraConfig? Jira, List<Receipt> Receipts, JiraMonitor? Monitor = null, JiraStatusPreferences? Statuses = null, List<JiraCreation>? Creations = null, Guid? MigrationSourceProjectId = null, List<WorktreeSearch>? Searches = null, List<JiraMrRecovery>? MrRecoveries = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record CreateTask(Guid RequestId, string Title, string Description, WorktreeLink? Worktree);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record LinkTask(Guid RequestId, int ExpectedRevision, WorktreeLink? Worktree);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record SaveJira(Guid RequestId, int ExpectedRevision, string BaseUrl, string? Token);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record SaveJiraSetup(Guid RequestId, int ExpectedRevision, string SourceUrl);
public sealed record JiraView(string BaseUrl, bool TokenConfigured, string UrlSource, string TokenSource, int Revision, bool CanStoreToken, DateTimeOffset ObservedAt, bool SetupCompleted, string? SourceUrl);
public sealed record JiraCheck(bool Connected, string Message, string? DisplayName, DateTimeOffset? CheckedAt, int Revision);
public sealed record TaskList(Guid ProjectId, IReadOnlyList<TaskItem> Items, DateTimeOffset ObservedAt);
public sealed record TaskReceipt(Guid RequestId, string State, TaskItem? Task, int? SettingsRevision, int? MonitorRevision = null, int? StatusRevision = null, JiraWorktreeLink? JiraWorktree = null);
public sealed record JiraWorktreeLink(string IssueId, int Revision, WorktreeLink? Worktree);
internal sealed record ObservedJiraTask(JiraAssignedIssue Issue, DateTimeOffset FirstObservedAt, DateTimeOffset ReadAt, string? Error = null, WorktreeLink? Worktree = null, int WorktreeRevision = 0);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record CreateJiraWorktree(Guid RequestId, int ExpectedRevision, string Description, string Model, string? Variant, Guid? PreviousRequestId = null);
internal sealed record OwnerCreationInput(Guid RequestId, string Description, string Model, string? Variant, Guid? PreviousRequestId);
internal sealed record JiraCreation(Guid RequestId, string IssueId, string AccountKey, string BaseUrl, int ExpectedRevision, string Digest, string PluginId, string ContractVersion,
    System.Text.Json.JsonElement Input, DateTimeOffset CreatedAt, string State = "Submitting", string? Message = null, string? Directory = null, string? Branch = null, string? Question = null, DateTimeOffset? CheckedAt = null, bool Dispatched = false, MonitorProblem? Problem = null, bool OwnerUi = false, Guid? OwnerRequestId = null, Guid? ProjectId = null);
internal sealed record JiraCreationStatus(Guid RequestId, string IssueId, string State, string? Message, string? Directory, string? Branch, string? Question, string Model, string? Variant, MonitorProblemView? Problem = null, bool OwnerUi = false, Guid? ProjectId = null);
internal sealed record JiraCreationView(JiraCreationStatus? Creation);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record OpenJiraCreation(Guid RequestId, int ExpectedRevision);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record TrackWorktreeCreation(Guid RequestId, Guid BindingId, string Kind, Guid? PreviousRequestId, string Model, string? Variant);
internal sealed record JiraCreationSurface(Guid BindingId, string PluginId, string Slot, string Element, string Description, Guid? PreviousRequestId, Guid? NativeRequestId, string? RepositoryPath);
internal sealed record JiraCreationUiView(JiraCreationStatus? Creation, JiraCreationSurface? Surface);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record CancelJiraCreation(Guid RequestId, Guid OriginalId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record JiraCreationReply(Guid RequestId, Guid OriginalId, long DecisionId, string OptionId);
internal sealed record MonitorProblem(string Code, string Message, string ExternalId, long? DecisionId = null, string Delivery = "Publishing", string? DeliveryError = null);
internal sealed record JiraMonitor(bool Enabled, int Revision, DateTimeOffset StartedAt, JiraAccount? Account, List<ObservedJiraTask> Items,
    string Phase, int Cursor, DateTimeOffset NextAt, DateTimeOffset CycleStartedAt, DateTimeOffset? LastReadAt = null,
    DateTimeOffset? LastCycleAt = null, MonitorProblem? Problem = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JiraLoading? Loading = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record MonitorCommand(Guid RequestId, int ExpectedRevision, string Action);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record MonitorReply(Guid RequestId, int ExpectedRevision, long DecisionId, string OptionId);
internal sealed record MonitorProblemView(string Code, string Message, long? DecisionId, string Delivery, string? DeliveryError);
internal sealed record JiraMonitorStatus(bool Enabled, int Revision, DateTimeOffset StartedAt, JiraAccount? Account,
    IReadOnlyList<ObservedJiraTask> Items, DateTimeOffset? LastReadAt, DateTimeOffset? LastCycleAt, MonitorProblemView? Problem,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JiraLoadingStatus? Loading = null);
internal sealed record MonitorView(Guid? ProjectId, JiraMonitorStatus? Monitor, bool Active, bool Queued, IReadOnlyList<JiraStatusRule> Statuses, IReadOnlyList<JiraCreationStatus>? Creations = null);
internal sealed record JiraStatusRule(string Id, string Name, string Color, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Terminal = false);
internal sealed record JiraStatusPreferences(int Revision, List<JiraStatusRule> Rules);
internal sealed record JiraStatusRow(string Id, string Name, string Color, int Count, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Terminal = false);
internal sealed record JiraStatusSettingsView(Guid? ProjectId, int Revision, IReadOnlyList<JiraStatusRow> Items);
internal sealed record BoardSource(Guid ProjectId, string Name, int Tasks);
internal sealed record BoardStatus(bool Ready, IReadOnlyList<BoardSource> Sources, string? Error = null, Guid? LegacyProjectId = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record InitializeBoard(Guid RequestId, Guid? SourceProjectId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record JiraStatusInput(string Id, string Color, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Terminal = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] internal sealed record SaveJiraStatuses(Guid RequestId, int ExpectedRevision, IReadOnlyList<JiraStatusInput> Rules);
public sealed record WorktreeChoice(string Directory, string? Branch);
public sealed record WorktreeCatalog(string? PluginId, bool Loaded, IReadOnlyList<WorktreeChoice> Items, DateTimeOffset? ObservedAt, string? Error);
internal sealed record ErrorView(string Error);
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = false)]
[JsonSerializable(typeof(ProjectState))]
[JsonSerializable(typeof(CreateTask))]
[JsonSerializable(typeof(LinkTask))]
[JsonSerializable(typeof(SaveJira))]
[JsonSerializable(typeof(SaveJiraSetup))]
[JsonSerializable(typeof(TaskList))]
[JsonSerializable(typeof(TaskReceipt))]
[JsonSerializable(typeof(JiraView))]
[JsonSerializable(typeof(JiraCheck))]
[JsonSerializable(typeof(WorktreeCatalog))]
[JsonSerializable(typeof(JiraWorktreeTagsView))]
[JsonSerializable(typeof(ErrorView))]
[JsonSerializable(typeof(JiraFilterPreview))]
[JsonSerializable(typeof(JiraSprintsPreview))]
[JsonSerializable(typeof(JiraReadError))]
[JsonSerializable(typeof(MonitorCommand))]
[JsonSerializable(typeof(MonitorReply))]
[JsonSerializable(typeof(MonitorView))]
[JsonSerializable(typeof(JiraStatusSettingsView))]
[JsonSerializable(typeof(SaveJiraStatuses))]
[JsonSerializable(typeof(CreateJiraWorktree))]
[JsonSerializable(typeof(JiraCreationView))]
[JsonSerializable(typeof(OwnerCreationInput))]
[JsonSerializable(typeof(CancelJiraCreation))]
[JsonSerializable(typeof(JiraCreationReply))]
[JsonSerializable(typeof(OpenJiraCreation))]
[JsonSerializable(typeof(TrackWorktreeCreation))]
[JsonSerializable(typeof(JiraCreationUiView))]
[JsonSerializable(typeof(BoardStatus))]
[JsonSerializable(typeof(InitializeBoard))]
[JsonSerializable(typeof(StartWorktreeSearch))]
[JsonSerializable(typeof(WorktreeSearchView))]
[JsonSerializable(typeof(SearchCommand))]
[JsonSerializable(typeof(SearchReply))]
[JsonSerializable(typeof(SearchContext))]
[JsonSerializable(typeof(MonitorPageView))]
internal partial class TaskJson : JsonSerializerContext;
