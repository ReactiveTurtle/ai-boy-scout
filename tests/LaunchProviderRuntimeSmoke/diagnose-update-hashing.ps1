param([Parameter(Mandatory=$true)][string]$Output,[switch]$PreloadUtility)
$ErrorActionPreference='Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
if ([IO.Directory]::Exists($Output)) { throw 'Choose a new diagnostic output.' }
[void][IO.Directory]::CreateDirectory($Output)
if ($PreloadUtility) { Import-Module Microsoft.PowerShell.Utility -ErrorAction Stop }
. ./scripts/todograph-plugin-installation.ps1
. ./scripts/todograph-plugin-update.ps1
$log = [Collections.Generic.List[string]]::new()
$log.Add('utilityModuleBefore=' + [bool](Get-Module Microsoft.PowerShell.Utility))
try {
    $prepared = New-TodoGraphPluginUpdate -PackagePath artifacts/launch-compact-card/prepared-8a3c91-r1/application-launch -PreviousPackagePath artifacts/launch-one-row/prepared-8a3c91-r1/application-launch -ExpectedVersion '1.2.16' -InstalledDirectory artifacts/todo-graph/plugins -TransactionDirectory (Join-Path $Output 'transaction')
    $log.Add('state=' + $prepared.State)
    $log.Add('journal=' + $prepared.Journal)
} catch {
    $log.Add($_.Exception.Message)
    $log.Add($_.ScriptStackTrace)
    $log.Add('errorId=' + $_.FullyQualifiedErrorId)
} finally {
    $log.Add('after=' + (@(Get-Command Get-FileHash -ListImported -ErrorAction SilentlyContinue | ForEach-Object Name) -join ','))
    $log | Set-Content (Join-Path $Output 'diagnostic.txt') -Encoding utf8
    $log | Write-Output
}
