param([switch]$CompileOnly)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run this script through scripts/invoke-verify.ps1.' }
if (-not $CompileOnly) {
foreach ($project in @('InboxQuestionPolicySmoke', 'TaskSupplementsSmoke', 'DevelopmentDialogueSmoke', 'TaskAnalysisQueueSmoke', 'TaskAnalystSmoke')) {
    & dotnet run --project "tests/$project"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
}
foreach ($project in @('TaskSupplementsSmoke', 'AgentApplicationLaunchSmoke', 'InboxIntegrationSmoke', 'TaskApplicationSmoke', 'ITR123ProcessInboxSmoke', 'ImplementationReadinessGateSmoke', 'StageAuthoritySpike', 'TaskImageArtifactsSmoke', 'InboxReplyImagesSmoke', 'ProcessDeletionSmoke', 'ProcessStartStageSmoke', 'OutgoingCountRoutesSmoke', 'ProcessConditionalRoutesSmoke', 'StagePromptPhasesSmoke', 'RuleReviewNativeSmoke', 'StageRuleFindingRecheckSmoke', 'ToolWorkSmoke', 'DevelopmentExecutionSmoke', 'OpenCodeSharedServiceSmoke', 'VkInboxSmoke', 'ITR136TelegramRepliesSmoke', 'IncomingWorkHandoffSmoke', 'ProcessManualRoutesSmoke', 'TaskFileReviewSmoke')) {
    & dotnet build "tests/$project"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
