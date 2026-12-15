using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveSelfImprovement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No backup/archive: the removed feature's content is deliberately discarded.
            // Retain log sequence positions, not payloads, to avoid retargeting existing human actions.
            migrationBuilder.Sql("PRAGMA secure_delete=ON;");
            migrationBuilder.Sql("""
                UPDATE process_runs
                SET Status='Blocked', CurrentUserPrompt=NULL, PendingUserResponse=NULL,
                    PendingInteractionId=NULL, LastUserActionJson=NULL,
                    Error='Механизм самоулучшения удалён. Продолжение не выполнялось. Проверьте состояние этапа и явно повторите его либо выберите другой процесс.'
                WHERE Status='WaitingForFeedback'
                   OR (Status='WaitingForUser' AND EXISTS (
                       SELECT 1 FROM process_run_log_entries AS entry
                       WHERE entry.ProcessRunId=process_runs.Id AND entry.Kind='FeedbackWaitReviewRequested'
                         AND json_valid(entry.Text)
                         AND UPPER(json_extract(entry.Text, '$.interactionId'))=process_runs.PendingInteractionId))
                   OR (Status IN ('Running','Blocked') AND EXISTS (
                       SELECT 1 FROM process_run_log_entries AS entry
                       WHERE entry.ProcessRunId=process_runs.Id AND entry.Kind='InfrastructureRecoveryRequested'
                         AND entry.Sequence=(SELECT MAX(last.Sequence) FROM process_run_log_entries AS last WHERE last.ProcessRunId=process_runs.Id)));
                UPDATE process_run_log_entries SET Kind='StageConclusion', Text='Служебное событие удалено.'
                WHERE Kind IN ('FeedbackWaitRegistered','FeedbackWaitReviewRequested','InfrastructureRecoveryRequested');
                DELETE FROM process_versions WHERE Origin='ai';
                """);

            migrationBuilder.DropTable(
                name: "application_panel_preparations");

            migrationBuilder.DropTable(
                name: "blocked_repair_reviews");

            migrationBuilder.DropTable(
                name: "process_feedback");

            migrationBuilder.DropTable(
                name: "process_feedback_events");

            migrationBuilder.DropTable(
                name: "process_feedback_workspaces");

            migrationBuilder.DropTable(
                name: "process_recovery_authorizations");

            migrationBuilder.DropTable(
                name: "process_recovery_candidates");

            migrationBuilder.DropTable(
                name: "process_recovery_scans");

            migrationBuilder.DropTable(
                name: "stage_scripts_preparations");

            migrationBuilder.DropTable(
                name: "process_recovery_assessments");

            migrationBuilder.DropTable(
                name: "process_feedback_follow_ups");

            migrationBuilder.DropColumn(
                name: "FeedbackId",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "FeedbackProcessId",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "HandedAt",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "HandoffError",
                table: "task_analyses");

            migrationBuilder.DropColumn(
                name: "HandoffStatus",
                table: "task_analyses");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "FeedbackId",
                table: "task_analyses",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FeedbackProcessId",
                table: "task_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HandedAt",
                table: "task_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffError",
                table: "task_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HandoffStatus",
                table: "task_analyses",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "application_panel_preparations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Assignment = table.Column<string>(type: "TEXT", nullable: false),
                    BaseSource = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    CreationAttempted = table.Column<bool>(type: "INTEGER", nullable: false),
                    DecisionId = table.Column<string>(type: "TEXT", nullable: false),
                    DraftSource = table.Column<string>(type: "TEXT", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    FeedbackThrough = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    PanelRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    ProfileVersion = table.Column<string>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PublishedDecisionId = table.Column<string>(type: "TEXT", nullable: true),
                    PublishedRevision = table.Column<long>(type: "INTEGER", nullable: true),
                    Report = table.Column<string>(type: "TEXT", nullable: true),
                    SessionId = table.Column<string>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_application_panel_preparations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_application_panel_preparations_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_application_panel_preparations_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_feedback",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ExecutionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SessionId = table.Column<string>(type: "TEXT", nullable: true),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    TaskAnalysisId = table.Column<long>(type: "INTEGER", nullable: true),
                    Text = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_feedback", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_feedback_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_feedback_events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    DecisionId = table.Column<string>(type: "TEXT", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestSha256 = table.Column<string>(type: "TEXT", nullable: true),
                    Role = table.Column<string>(type: "TEXT", nullable: false),
                    SessionId = table.Column<string>(type: "TEXT", nullable: true),
                    Text = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_feedback_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_feedback_events_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Recreate only empty schema, never removed history. Preserve the original inline
            // self-FK shape: AddRepairWorkDependencies.Down drops those columns with raw SQLite
            // ALTER TABLE, which cannot drop a column referenced by a table-level constraint.
            migrationBuilder.Sql("""
                CREATE TABLE "process_feedback_follow_ups" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_process_feedback_follow_ups" PRIMARY KEY AUTOINCREMENT,
                    "AcceptanceCriteria" TEXT NOT NULL,
                    "Assignment" TEXT NOT NULL,
                    "Attempt" INTEGER NOT NULL,
                    "ChatId" TEXT NULL,
                    "ContinuationKind" TEXT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    "DecisionId" TEXT NOT NULL,
                    "DependencyResultFingerprint" TEXT NULL,
                    "DependsOnWorkId" INTEGER NULL REFERENCES "process_feedback_follow_ups"("Id") ON DELETE NO ACTION,
                    "Error" TEXT NULL,
                    "Kind" TEXT NOT NULL,
                    "Position" INTEGER NOT NULL,
                    "ProcessId" TEXT NOT NULL,
                    "ProcessRevision" INTEGER NOT NULL,
                    "ProfileId" TEXT NULL,
                    "ProfileRevision" TEXT NULL,
                    "RequiresCoordinatorAcceptance" INTEGER NOT NULL,
                    "Revision" INTEGER NOT NULL,
                    "SourceContext" TEXT NOT NULL,
                    "Status" TEXT NOT NULL,
                    "SupersededByWorkId" INTEGER NULL REFERENCES "process_feedback_follow_ups"("Id") ON DELETE NO ACTION,
                    "VerificationResult" TEXT NULL,
                    "WorkReport" TEXT NULL,
                    CONSTRAINT "FK_process_feedback_follow_ups_processes_ProcessId" FOREIGN KEY ("ProcessId") REFERENCES "processes" ("Id") ON DELETE CASCADE
                );
                """);

            migrationBuilder.CreateTable(
                name: "process_feedback_workspaces",
                columns: table => new
                {
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AppliedRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    Assignment = table.Column<string>(type: "TEXT", nullable: true),
                    BaseRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    BaseSource = table.Column<string>(type: "TEXT", nullable: true),
                    CompletedThrough = table.Column<long>(type: "INTEGER", nullable: false),
                    CoordinatorContext = table.Column<string>(type: "TEXT", nullable: true),
                    CoordinatorPromptId = table.Column<string>(type: "TEXT", nullable: true),
                    CoordinatorSessionId = table.Column<string>(type: "TEXT", nullable: true),
                    CoordinatorStatus = table.Column<string>(type: "TEXT", nullable: false),
                    CoordinatorSummary = table.Column<string>(type: "TEXT", nullable: false),
                    DraftSource = table.Column<string>(type: "TEXT", nullable: true),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    Paused = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReviewedThrough = table.Column<long>(type: "INTEGER", nullable: false),
                    WorkerSessionId = table.Column<string>(type: "TEXT", nullable: true),
                    WorkerStatus = table.Column<string>(type: "TEXT", nullable: false),
                    WorkerSummary = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_feedback_workspaces", x => x.ProcessId);
                    table.ForeignKey(
                        name: "FK_process_feedback_workspaces_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stage_scripts_preparations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Assignment = table.Column<string>(type: "TEXT", nullable: false),
                    BaseSource = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    CreationAttempted = table.Column<bool>(type: "INTEGER", nullable: false),
                    DecisionId = table.Column<string>(type: "TEXT", nullable: false),
                    DraftSource = table.Column<string>(type: "TEXT", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    FeedbackThrough = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<int>(type: "INTEGER", nullable: false),
                    ProcessId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    PublishedDecisionId = table.Column<string>(type: "TEXT", nullable: true),
                    PublishedRevision = table.Column<long>(type: "INTEGER", nullable: true),
                    Report = table.Column<string>(type: "TEXT", nullable: true),
                    SessionId = table.Column<string>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_scripts_preparations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_scripts_preparations_processes_ProcessId",
                        column: x => x.ProcessId,
                        principalTable: "processes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_stage_scripts_preparations_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "blocked_repair_reviews",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                    Comment = table.Column<string>(type: "TEXT", nullable: true),
                    Conclusion = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    EvidenceJson = table.Column<string>(type: "TEXT", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    NextStep = table.Column<string>(type: "TEXT", nullable: true),
                    RepairRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    WorkId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_blocked_repair_reviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_blocked_repair_reviews_process_feedback_follow_ups_WorkId",
                        column: x => x.WorkId,
                        principalTable: "process_feedback_follow_ups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_recovery_assessments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChatId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ContextJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    DecisionJson = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    InputRevision = table.Column<string>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<string>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_recovery_assessments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_recovery_assessments_process_feedback_follow_ups_WorkId",
                        column: x => x.WorkId,
                        principalTable: "process_feedback_follow_ups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_recovery_candidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AssessmentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    AuthorizationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    LeaseId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LeaseUntil = table.Column<long>(type: "INTEGER", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RequestId = table.Column<string>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    TaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_recovery_candidates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_recovery_candidates_process_feedback_follow_ups_WorkId",
                        column: x => x.WorkId,
                        principalTable: "process_feedback_follow_ups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_recovery_scans",
                columns: table => new
                {
                    WorkId = table.Column<long>(type: "INTEGER", nullable: false),
                    Cursor = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    NextScanAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_recovery_scans", x => x.WorkId);
                    table.ForeignKey(
                        name: "FK_process_recovery_scans_process_feedback_follow_ups_WorkId",
                        column: x => x.WorkId,
                        principalTable: "process_feedback_follow_ups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "process_recovery_authorizations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AssessmentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ContinuationJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    EnvelopeJson = table.Column<string>(type: "TEXT", nullable: true),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    ExecutionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    InteractionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    TaskId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_recovery_authorizations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_process_recovery_authorizations_process_recovery_assessments_AssessmentId",
                        column: x => x.AssessmentId,
                        principalTable: "process_recovery_assessments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_application_panel_preparations_ProcessId",
                table: "application_panel_preparations",
                column: "ProcessId",
                unique: true,
                filter: "Status IN ('DraftQueued', 'Editing', 'Reporting', 'Ready')");

            migrationBuilder.CreateIndex(
                name: "IX_application_panel_preparations_ProcessId_DecisionId",
                table: "application_panel_preparations",
                columns: new[] { "ProcessId", "DecisionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_application_panel_preparations_ProjectId",
                table: "application_panel_preparations",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_blocked_repair_reviews_Status_Id",
                table: "blocked_repair_reviews",
                columns: new[] { "Status", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_blocked_repair_reviews_WorkId_Attempt",
                table: "blocked_repair_reviews",
                columns: new[] { "WorkId", "Attempt" },
                unique: true,
                filter: "\"Status\" IN ('Queued', 'Running')");

            migrationBuilder.CreateIndex(
                name: "IX_blocked_repair_reviews_WorkId_RequestId",
                table: "blocked_repair_reviews",
                columns: new[] { "WorkId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_ProcessId_Id",
                table: "process_feedback",
                columns: new[] { "ProcessId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_TaskAnalysisId",
                table: "process_feedback",
                column: "TaskAnalysisId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_events_ProcessId_DecisionId",
                table: "process_feedback_events",
                columns: new[] { "ProcessId", "DecisionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_events_ProcessId_Id",
                table: "process_feedback_events",
                columns: new[] { "ProcessId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_follow_ups_DependsOnWorkId",
                table: "process_feedback_follow_ups",
                column: "DependsOnWorkId");

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_follow_ups_ProcessId_DecisionId_Position",
                table: "process_feedback_follow_ups",
                columns: new[] { "ProcessId", "DecisionId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_follow_ups_ProcessId_Id",
                table: "process_feedback_follow_ups",
                columns: new[] { "ProcessId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_process_feedback_follow_ups_SupersededByWorkId",
                table: "process_feedback_follow_ups",
                column: "SupersededByWorkId");

            migrationBuilder.CreateIndex(
                name: "IX_process_recovery_assessments_WorkId_RequestId_InputRevision",
                table: "process_recovery_assessments",
                columns: new[] { "WorkId", "RequestId", "InputRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_recovery_authorizations_AssessmentId",
                table: "process_recovery_authorizations",
                column: "AssessmentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_recovery_authorizations_RunId_ExecutionId_InteractionId",
                table: "process_recovery_authorizations",
                columns: new[] { "RunId", "ExecutionId", "InteractionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_process_recovery_candidates_Status_LeaseUntil",
                table: "process_recovery_candidates",
                columns: new[] { "Status", "LeaseUntil" });

            migrationBuilder.CreateIndex(
                name: "IX_process_recovery_candidates_WorkId_RequestId",
                table: "process_recovery_candidates",
                columns: new[] { "WorkId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_scripts_preparations_ProcessId",
                table: "stage_scripts_preparations",
                column: "ProcessId",
                unique: true,
                filter: "Status IN ('DraftQueued', 'Editing', 'Reporting', 'Ready')");

            migrationBuilder.CreateIndex(
                name: "IX_stage_scripts_preparations_ProcessId_DecisionId",
                table: "stage_scripts_preparations",
                columns: new[] { "ProcessId", "DecisionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_scripts_preparations_ProjectId",
                table: "stage_scripts_preparations",
                column: "ProjectId");
        }
    }
}
