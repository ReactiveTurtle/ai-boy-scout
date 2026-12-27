# One-shot child bootstrap for an explicitly NEW Windows Terminal test window.
# No provider calls, window activation, retries or broad process cleanup.
param([Parameter(Mandatory)][string]$StatePath,[Parameter(Mandatory)][string]$LaunchId)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'focus-owned.ps1')
$intent=Get-Content -Raw "$StatePath.launch.json" | ConvertFrom-Json -DateKind String
if ($intent.launchId -cne $LaunchId -or $intent.terminalMode -cne 'dedicated-wt-v1' -or
    !$intent.exe -or !$intent.directory -or !$intent.session -or !$intent.terminalTitle) { throw 'Original dedicated launch identity differs.' }
if (Test-Path -LiteralPath $StatePath) { throw 'Original client already recorded; no second launch.' }
Write-OwnedFocusRecord "$StatePath.child-attempt.json" @{launchId=$LaunchId;state='Attempting';outcome='Unknown';supervisorPid=$PID}
$environment=@{BOY_SCOUT_VERIFY_SESSION=$null;BOY_SCOUT_UPDATE_SESSION=$null;BOY_SCOUT_UPDATE_MODE=$null;
  BOY_SCOUT_WISHES_TUI_PROOF=$null;OPENCODE_CLI_CONFIG_CONTENT=$null}
if ($intent.proofDirectory) {
    $environment.BOY_SCOUT_WISHES_TUI_PROOF=$intent.proofDirectory
    $environment.OPENCODE_CLI_CONFIG_CONTENT=@{plugins=@((Join-Path $PSScriptRoot 'driver'))} | ConvertTo-Json -Compress
}
$supervisor=Get-Process -Id $PID
$child=Start-Process -FilePath $intent.exe -ArgumentList @('-s',$intent.session,"`"$($intent.directory)`"") `
    -WorkingDirectory $intent.directory -NoNewWindow -Environment $environment -PassThru
Write-OwnedFocusRecord $StatePath @{pid=$child.Id;started=$child.StartTime.ToUniversalTime().ToString('o');exe=$intent.exe;
  session=$intent.session;launchId=$LaunchId;terminalMode=$intent.terminalMode;terminalTitle=$intent.terminalTitle;
  supervisor=@{pid=$PID;exe=$supervisor.Path;started=$supervisor.StartTime.ToUniversalTime().ToString('o')}}
$child.WaitForExit()
