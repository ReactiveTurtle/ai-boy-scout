$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$tools = Join-Path $env:LOCALAPPDATA 'Temp/opencode/plugin-unload-diagnostics-82a4d1f6'
$tool = Join-Path $tools 'dotnet-dump.exe'
if (-not (Test-Path -LiteralPath $tool)) {
    dotnet tool install dotnet-dump --version 10.0.750501 --tool-path $tools --add-source https://api.nuget.org/v3/index.json
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$prior = $env:PLUGIN_MIGRATION_DUMP_TOOL
try {
    $env:PLUGIN_MIGRATION_DUMP_TOOL = $tool
    dotnet run --project tests/PluginWorkflowSmoke -- --migration-reload --migration-id gitlab-comments
    exit $LASTEXITCODE
} finally { $env:PLUGIN_MIGRATION_DUMP_TOOL = $prior }
