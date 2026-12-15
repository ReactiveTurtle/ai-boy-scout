$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
foreach ($script in @('install-todograph-autostart.ps1', 'remove-todograph-autostart.ps1', 'todograph-opencode.ps1')) {
    $parseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root "scripts\$script"), [ref]$null, [ref]$parseErrors) | Out-Null
    if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
}
$install = Get-Content (Join-Path $root 'scripts\install-todograph-autostart.ps1') -Raw
if ($install -match 'Start-ScheduledTask -TaskName .TodoGraph.OpenCode|RestartOpenCode|/global/health') {
    throw 'Installation still starts/restarts/probes the legacy dedicated server.'
}
. (Join-Path $root 'scripts\todograph-opencode.ps1')

# Mocks only: no service, task or process is changed by this test.
$script:task = $null
$script:stopped = 0
$script:unregistered = 0
function Get-ScheduledTask { param($TaskName, $ErrorAction) return $script:task }
function Stop-ScheduledTask { param($TaskName) $script:stopped++ }
function Unregister-ScheduledTask { param($TaskName, $Confirm) $script:unregistered++ }
function Get-NetTCPConnection {
    param($State, $LocalPort, $ErrorAction)
    if ($LocalPort -ne 4096) { throw 'Attempted to manage the native shared service.' }
    return @()
}
Remove-TodoGraphLegacyOpenCode -RepositoryRoot $root
if ($script:stopped -or $script:unregistered) { throw 'Missing legacy task caused a lifecycle operation.' }
$script:task = [pscustomobject]@{ State = 'Running'; Actions = [pscustomobject]@{ Arguments = '-File C:\other\run-todograph-opencode-background.ps1' } }
$rejected = $false
try { Remove-TodoGraphLegacyOpenCode -RepositoryRoot $root } catch { $rejected = $true }
if (-not $rejected -or $script:stopped -or $script:unregistered) { throw 'Foreign legacy task was changed.' }
$script:task.Actions.Arguments = '-File "' + (Join-Path $root 'scripts\run-todograph-opencode-background.ps1') + '"'
Remove-TodoGraphLegacyOpenCode -RepositoryRoot $root
if ($script:stopped -ne 1 -or $script:unregistered -ne 1) { throw 'Owned legacy watchdog was not retired.' }
'PASS: installer/remover syntax, no dedicated startup/restart, missing/foreign task safety, owned watchdog retirement without shared-service management'
