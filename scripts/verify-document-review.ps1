param(
    [Parameter(Mandatory = $true)]
    [string]$SessionId,
    [ValidateSet('lines', 'all')]
    [string]$Scenario = 'lines',
    [string]$TempRoot = (Join-Path $env:TEMP 'opencode'),
    [string]$PlaywrightModule = (Join-Path $env:USERPROFILE '.config\opencode\node_modules\playwright')
)
$ErrorActionPreference = 'Stop'
foreach ($path in @($TempRoot, $PlaywrightModule)) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Verification dependency does not exist: $path" }
}
$temp = $TempRoot.Replace("'", "''")
$playwright = $PlaywrightModule.Replace("'", "''")
$command = "npm.cmd run build:todo-graph; if (`$LASTEXITCODE -eq 0) { dotnet run --project tests/ITR110DocumentReviewSmoke -- '$temp' '$playwright' '$Scenario' }"
& (Join-Path $PSScriptRoot 'invoke-verify.ps1') -SessionId $SessionId -Command $command
exit $LASTEXITCODE
