param([switch]$Browser, [switch]$HistoricalArtifactReview, [switch]$HistoricalRuntime)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
dotnet build BoyScout.sln
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet build src/AppHost/AppHost.csproj
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node tests/WorkspaceProcessSmoke/view-model.cjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node tests/RepositoryWorkspaceSmoke/view-model.cjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$projects = @('TodoGraphMigrationDriftSmoke', 'ModuleArchitectureSmoke', 'AppHostSmoke', 'InlineCommentValidatorSmoke',
    'RuleReviewFlowSmoke', 'StageRuleDispatchSmoke', 'StageRuleFindingRecheckDispatchSmoke', 'StageAutomationSmoke')
foreach ($project in $projects) {
    dotnet run --project "tests/$project"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
dotnet run --project tests/StageRuleDispatchSmoke -- --workspace
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/StageRuleFindingRecheckDispatchSmoke -- --workspace
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($HistoricalArtifactReview) {
    # BSR-000366: optional historical-schema fixture, not a passing prerequisite of the modern workspace suite.
    dotnet run --project tests/ITR093ArtifactReviewSmoke -- "$env:LOCALAPPDATA/Temp/opencode"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if ($HistoricalRuntime) {
    # ITR094 is known to fail before its scenario (BSR-000367). These older fixtures are explicit extra checks.
    foreach ($project in @('ITR094ProcessSwitchSmoke', 'ITR144TaskTimelineSmoke', 'ITR126SessionCleanupSmoke')) {
        dotnet run --project "tests/$project" -- "$env:LOCALAPPDATA/Temp/opencode"
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}
if ($Browser) {
    dotnet run --project tests/RepositoryWorkspaceSmoke -- --browser
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    dotnet run --project tests/WorkspaceProcessSmoke -- --browser
} else {
    dotnet run --project tests/RepositoryWorkspaceSmoke
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    dotnet run --project tests/WorkspaceProcessSmoke
}
exit $LASTEXITCODE
