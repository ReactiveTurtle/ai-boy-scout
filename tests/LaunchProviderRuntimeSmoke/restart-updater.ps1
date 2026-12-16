$ErrorActionPreference = 'Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-restart-admission.ps1')
$root = Join-Path (Get-Location) ('artifacts/restart-updater-wiring/' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$api = Join-Path $root 'TodoGraph.Api.dll'
[IO.File]::WriteAllText($api, 'Own inert PluginMaintenanceClient marker; never executed.')
[IO.File]::WriteAllText((Join-Path $root 'TodoGraph.Plugins.Host.dll'), 'Own inert PluginRestartController PrepareRetirementRecoveryRestartAsync markers; never executed.')
$session = $env:BOY_SCOUT_VERIFY_SESSION
$operation = [guid]::NewGuid()
$priorSession = $env:BOY_SCOUT_UPDATE_SESSION; $priorMode = $env:BOY_SCOUT_UPDATE_MODE
$script:calls = [Collections.Generic.List[object]]::new()
$script:replies = [Collections.Generic.Queue[object]]::new()
function Invoke-TodoGraphRestartClient {
    param($HostDll, $Action, $SessionId, $OperationId, $PluginId, $Version, $SecondPluginId, $SecondVersion)
    $script:calls.Add([pscustomobject]@{Action=$Action;OperationId=$OperationId;SessionId=$SessionId;PluginId=$PluginId;Version=$Version;SecondPluginId=$SecondPluginId;SecondVersion=$SecondVersion})
    if (!$script:replies.Count) { throw 'Unexpected client call in owned wiring fixture.' }
    $script:replies.Dequeue()
}
function Reply($State, $Code = 0) { $script:replies.Enqueue([pscustomobject]@{ExitCode=$Code;Output=($State + ': owned fixture')}) }
function Check($Value, $Message) { if (!$Value) { throw $Message } }
function Refuses([scriptblock]$Action) { try { & $Action } catch { return }; throw 'Expected refusal did not occur.' }
$argsForGate = @{HostDll=$api;SessionId=$session;OperationId=$operation;PluginId='owner-fixture';Version='1.0.0';SecondPluginId='engine-fixture';SecondVersion='2.0.0'}
try {
    $env:BOY_SCOUT_UPDATE_SESSION = $null; $env:BOY_SCOUT_UPDATE_MODE = $null
    Refuses { Enter-TodoGraphRestartAdmission @argsForGate }
    Check ($script:calls.Count -eq 0) 'Missing updater context reached native client.'
    $env:BOY_SCOUT_UPDATE_SESSION = $session; $env:BOY_SCOUT_UPDATE_MODE = 'Exclusive'
    Reply 'RestartPrepared'; Enter-TodoGraphRestartAdmission @argsForGate
    Check ($script:calls[0].PluginId -ceq 'owner-fixture' -and $script:calls[0].SecondPluginId -ceq 'engine-fixture') 'Exact pair was not forwarded.'
    Reply 'RestartPrepared'; Enter-TodoGraphRestartAdmission @argsForGate -RetirementRecovery
    Check ($script:calls[1].Action -ceq 'RestartRecoverPrepare') 'Addressed pair recovery silently used ordinary Prepare or a new operation.'
    Reply 'Succeeded'; Refuses { Enter-TodoGraphRestartAdmission @argsForGate }
    Reply 'RestartPreparing' 2; Refuses { Enter-TodoGraphRestartAdmission @argsForGate }
    Reply 'RestartPrepared'; Reply 'RestartCancelled'
    Undo-TodoGraphRestartAdmission -HostDll $api -SessionId $session -OperationId $operation
    Check (($script:calls | Select-Object -Last 3 | ForEach-Object Action) -join ',' -ceq 'RestartPrepare,RestartStatus,RestartCancel') 'Lost response replayed Prepare instead of addressed Status/Cancel.'
    Reply 'RestartFailed'; Undo-TodoGraphRestartAdmission -HostDll $api -SessionId $session -OperationId $operation
    Reply 'Rejected' 2; Refuses { Undo-TodoGraphRestartAdmission -HostDll $api -SessionId $session -OperationId $operation }
    Check (@($script:calls | Where-Object { $_.OperationId -ne $operation -or $_.SessionId -cne $session }).Count -eq 0) 'Original address/session changed.'
    Check ($script:replies.Count -eq 0) 'Not all expected transitions ran.'
    $installer = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../scripts/install-todograph-autostart.ps1'))
    Check ($installer.IndexOf('Enter-TodoGraphRestartAdmission -HostDll') -lt $installer.IndexOf('$stopAttempted = $true')) 'Updater can stop before mandatory gate.'
    foreach ($name in @('RestartPluginId','RestartPluginVersion','RestartDependencyId','RestartDependencyVersion','RestartOperationId')) {
        Check (($installer.Split([string[]]@("-$name"), [StringSplitOptions]::None)).Count -ge 3) "Guard argument $name lost across elevation/update re-entry."
    }
    $tokens = $null; $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '../../scripts/install-todograph-autostart.ps1'), [ref]$tokens, [ref]$errors)
    Check (!$errors.Count) 'Installer PowerShell syntax is invalid.'
    [pscustomobject]@{passed=$true;mockedClientOnly=$true;prepareBeforeStop=$true;exactUuidPairAndSession=$true;lostReplyUsesStatus=$true;addressedCancel=$true;productionTouched=$false;calls=$script:calls} |
        ConvertTo-Json -Depth 6 | Set-Content (Join-Path $root 'result.json') -Encoding utf8
    Write-Host "PASS updater wiring / owned mocked CLI / no installed host or processes touched: $root"
} finally {
    $env:BOY_SCOUT_UPDATE_SESSION=$priorSession; $env:BOY_SCOUT_UPDATE_MODE=$priorMode
}
