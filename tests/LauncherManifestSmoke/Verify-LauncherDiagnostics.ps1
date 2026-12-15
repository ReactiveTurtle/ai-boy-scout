param([string]$LauncherDirectory = 'C:\projects\service-management\.todograph\launch\local-stand')
$ErrorActionPreference='Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$repository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$root=Join-Path $repository ('artifacts\launcher-diagnostics\'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$utf8=[Text.UTF8Encoding]::new($false)
$expected=[ordered]@{
    'Run-Stand.ps1'='BFC93CC26444FA6097D23CAE06F1A6FB995D26F16A8B2497BA8BFFFBE1E5D73A'
    'Read-Stand.ps1'='DC67854FF56C5CEBBE5B952AEB2AC261FBEBE19E80C2123A9C60430936C536AB'
    'Write-StandJsonAtomically.ps1'='6982B8FBB5ACE43D957E1B5D9F3733776DF5461C6DF5D425F237C7E0D662016B'
}
$snapshots=@{}; $proof=[Collections.Generic.List[object]]::new()
function Check([bool]$Value,[string]$Message) { if (-not $Value) { throw $Message } }
function Hash([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Record([string]$Name,$Data) { $proof.Add([pscustomobject]@{name=$Name;data=$Data}); Write-Host "PASS: $Name" }
function Parse([string]$Text) {
    $tokens=$null; $errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseInput($Text,[ref]$tokens,[ref]$errors)
    Check ($errors.Count -eq 0) 'PowerShell syntax error.'
    return $ast
}
function Source-Function($Ast,[string]$Name) {
    $found=@($Ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $Name},$false))
    Check ($found.Count -eq 1) "Missing/ambiguous source function $Name"
    return $found[0].Extent.Text
}
foreach ($entry in $expected.GetEnumerator()) {
    $path=Join-Path $LauncherDirectory $entry.Key
    Check ((Hash $path) -eq $entry.Value) "Unreviewed source: $($entry.Key)"
    $bytes=[IO.File]::ReadAllBytes($path)
    $snapshots[$entry.Key]=$utf8.GetString($bytes)
    [IO.File]::WriteAllBytes((Join-Path $root $entry.Key),$bytes)
}
$runAst=Parse $snapshots['Run-Stand.ps1']; $readAst=Parse $snapshots['Read-Stand.ps1']
$logger=Source-Function $runAst 'Write-StandFailure'
Check ($logger -ceq (Source-Function $readAst 'Write-StandFailure')) 'The two scoped loggers differ unexpectedly.'
$save=Source-Function $runAst 'Save-State'
$main=@($runAst.EndBlock.Statements | Where-Object { $_ -is [Management.Automation.Language.TryStatementAst] })
Check ($main.Count -eq 1) 'Expected one Run main try.'
$secret='synthetic-never-log-'+[guid]::NewGuid().ToString('N')
$primaryException=[InvalidOperationException]::new('primary-'+$secret)
$primary=[Management.Automation.ErrorRecord]::new($primaryException,'fixture-primary',[Management.Automation.ErrorCategory]::InvalidOperation,$secret)

# Only source functions and the actual catch/finally are executed; no Run top-level/preflight/build/runtime.
$preamble=@'
param([string]$Folder,[string]$Scenario,[Management.Automation.ErrorRecord]$InjectedPrimary,[string]$Helper)
$ErrorActionPreference='Stop'
. $Helper
$TaskId=[guid]::NewGuid(); $diagnosticPhase='fixture'; $diagnosticLogPath=Join-Path $Folder 'launcher-errors.jsonl'
$runDirectory=Join-Path $Folder 'run'; $taskRoot=Join-Path $Folder 'task'
[IO.Directory]::CreateDirectory($runDirectory) | Out-Null
[IO.Directory]::CreateDirectory($taskRoot) | Out-Null
$manifestPath=Join-Path $taskRoot 'stand.json'
$state=[pscustomobject]@{state='building';processes=@();nginx=[pscustomobject]@{containerId=$null};secret=$InjectedPrimary.TargetObject}
$children=@(); $primaryFailure=$null
$taskLease=[IO.File]::Open((Join-Path $taskRoot 'owner.lock'),'OpenOrCreate','ReadWrite','None')
$worktreeLease=[IO.File]::Open((Join-Path $Folder 'worktree.lock'),'OpenOrCreate','ReadWrite','None')
$manifestLock=$null; $diagnosticLock=$null
function docker { throw [IO.IOException]::new('cleanup-'+$InjectedPrimary.TargetObject) }
if ($Scenario -in @('primary-cleanup','cleanup-only')) { $state.nginx.containerId='fixture-container' }
if ($Scenario -in @('manifest-run','manifest-task')) {
    $target=Join-Path $runDirectory 'stand.json'
    if ($Scenario -eq 'manifest-task') { $target=$manifestPath }
    [IO.File]::WriteAllText($target,'{"original":true}')
    $manifestLock=[IO.File]::Open($target,'Open','Read','Read')
}
if ($Scenario -eq 'log-unavailable') { [IO.Directory]::CreateDirectory($diagnosticLogPath) | Out-Null }
if ($Scenario -eq 'log-full') { [IO.File]::WriteAllText($diagnosticLogPath,('x'*262144)) }
if ($Scenario -eq 'log-locked') { $diagnosticLock=[IO.File]::Open($diagnosticLogPath,'OpenOrCreate','ReadWrite','None') }
'@
function Invoke-RunFixture([string]$Name,$Ast,[string]$Functions) {
    $folder=Join-Path $root $Name; [IO.Directory]::CreateDirectory($folder) | Out-Null
    $try=@($Ast.EndBlock.Statements | Where-Object { $_ -is [Management.Automation.Language.TryStatementAst] })[0]
    $catch=$try.CatchClauses[0].Extent.Text; $finally=$try.Finally.Extent.Text
    $body='if ($Scenario -eq ''cleanup-only'') { } elseif ($Scenario -in @(''manifest-run'',''manifest-task'')) { Save-State } else { throw $InjectedPrimary }'
    $cleanup='finally { if ($manifestLock) { $manifestLock.Dispose() }; if ($diagnosticLock) { $diagnosticLock.Dispose() }; $taskLease.Dispose(); $worktreeLease.Dispose() }'
    $script=$preamble+"`n"+$Functions+"`ntry { try { $body } $catch finally $finally } $cleanup"
    $null=Parse $script
    $harness=Join-Path $folder 'Run-Stand.ps1'; [IO.File]::WriteAllText($harness,$script,$utf8)
    $caught=$null
    try { & $harness -Folder $folder -Scenario $Name -InjectedPrimary $primary -Helper (Join-Path $root 'Write-StandJsonAtomically.ps1') | Out-Null }
    catch { $caught=$_ }
    Check ($null -ne $caught) "Expected fixture failure: $Name"
    return [pscustomobject]@{folder=$folder;failure=$caught}
}
function Journal([string]$Path) {
    $text=[IO.File]::ReadAllText($Path)
    Check (-not $text.Contains($secret)) 'Secret leaked to diagnostic journal.'
    return ,@($text -split "`n" | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json })
}

$baseline=Join-Path $repository 'artifacts\launcher-diagnostics\baseline-itr036-d71c9a\Run-Stand.ps1'
Check ((Hash $baseline) -eq '713C69D3DA8EDFC940F78340371348EAA9FF6AFACFA6C8B40F2D51589236BC99') 'Baseline changed.'
$oldAst=Parse ([IO.File]::ReadAllText($baseline))
$old=Invoke-RunFixture 'primary-cleanup' $oldAst (Source-Function $oldAst 'Save-State')
Check (-not [object]::ReferenceEquals($old.failure.Exception,$primaryException) -and $old.failure.Exception.Message.StartsWith('cleanup-')) 'Baseline did not reproduce masking.'
# Keep the baseline evidence before the candidate uses the same named scenario directory.
[IO.Directory]::Move($old.folder,($old.folder+'-baseline'))
Record 'Original catch/finally masks primary with cleanup failure; reproduced without runtime' $null

$case=Invoke-RunFixture 'primary-cleanup' $runAst ($logger+"`n"+$save)
Check ([object]::ReferenceEquals($case.failure.Exception,$primaryException)) 'Cleanup replaced the primary exception.'
$events=Journal (Join-Path $case.folder 'launcher-errors.jsonl')
Check (($events.kind -join ',') -eq 'primary,cleanup') 'Primary and cleanup were not separate events.'
foreach ($name in @('task\owner.lock','worktree.lock')) {
    $stream=[IO.File]::Open((Join-Path $case.folder $name),'Open','ReadWrite','None'); $stream.Dispose()
}
Record 'Candidate preserves original exception identity, separate primary/cleanup diagnostics and owned lease release' $events
$case=Invoke-RunFixture 'cleanup-only' $runAst ($logger+"`n"+$save)
Check ($case.failure.Exception.Message.StartsWith('cleanup-')) 'Standalone cleanup failure was swallowed.'
Check ((Journal (Join-Path $case.folder 'launcher-errors.jsonl')).kind -eq 'cleanup') 'Unexpected primary for successful body.'
Record 'Standalone cleanup failure still fails, without inventing primary failure' $null

foreach ($name in @('manifest-run','manifest-task')) {
    $case=Invoke-RunFixture $name $runAst ($logger+"`n"+$save)
    $events=Journal (Join-Path $case.folder 'launcher-errors.jsonl')
    $failures=@($events | Where-Object kind -eq 'manifest-write')
    Check ($failures.Count -eq 3 -and @($events | Where-Object kind -eq 'primary').Count -eq 1) 'Missing manifest/primary/secondary evidence.'
    Check (@($events | Where-Object kind -eq 'failed-state-write').Count -eq 1 -and @($events | Where-Object kind -eq 'stopped-state-write').Count -eq 1) 'Secondary save errors disappeared.'
    $relative='run\stand.json'; if ($name -eq 'manifest-task') { $relative='task\stand.json' }
    $target=Join-Path $case.folder $relative
    foreach ($entry in $failures) {
        Check ($entry.targetPath -eq $target -and @($entry.exceptions | Where-Object win32Code -eq 32).Count -gt 0 -and $entry.frames.Count -gt 0) 'Wrong target/code/source frames.'
    }
    Check ([IO.File]::ReadAllText($target) -ceq '{"original":true}') 'Target destroyed by diagnostic failure path.'
    Record "Actual manifest conflict: $name keeps target/code/frames and separate failed/stopped writes" $events
}
foreach ($name in @('log-unavailable','log-full','log-locked')) {
    $case=Invoke-RunFixture $name $runAst ($logger+"`n"+$save)
    Check ([object]::ReferenceEquals($case.failure.Exception,$primaryException)) 'Logger failure replaced primary.'
    Record "Logger is best-effort: $name cannot replace primary or reveal message" $null
}
Check ((Get-Item -LiteralPath (Join-Path $root 'log-full\launcher-errors.jsonl')).Length -eq 262144) 'Diagnostic size cap failed.'

# Read-Stand is executed only as a byte-identical copy rooted in a private fake project.
$fakeProject=Join-Path $root 'read-project'; $copy=Join-Path $fakeProject '.todograph\launch\local-stand'
[IO.Directory]::CreateDirectory($copy) | Out-Null
foreach ($name in @('Read-Stand.ps1','Write-StandJsonAtomically.ps1')) { [IO.File]::WriteAllText((Join-Path $copy $name),$snapshots[$name],$utf8) }
function docker { Check (($args | Select-Object -First 2) -join '|' -eq 'ps|-aq') 'Unexpected Docker invocation.'; Set-Variable LASTEXITCODE 0 -Scope 1 }
function Get-CimInstance { throw 'Unexpected CIM: fixture has no processes.' }
$localData=Join-Path $root 'read-localdata'; $beforeLocalData=$env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA=$localData
    foreach ($name in @('untrusted-identity','locked-run','locked-task')) {
        $task=[guid]::NewGuid(); $taskRoot=Join-Path $fakeProject ('.todograph\runtime\stands\'+$task.ToString('N'))
        $runDirectory=Join-Path $localData ('Temp\opencode\sm-todograph-'+$task.ToString('N')+'-fixture')
        [IO.Directory]::CreateDirectory($taskRoot) | Out-Null; [IO.Directory]::CreateDirectory($runDirectory) | Out-Null
        $manifest=Join-Path $taskRoot 'stand.json'; $runManifest=Join-Path $runDirectory 'stand.json'
        $state=[pscustomobject]@{taskId=$task.ToString();manifestPath=$manifest;processes=@();runId='fixture';runDirectory=$runDirectory;state='stopped';cleanup=$null;ui=$null;api=$null;internalApi=$null;appUrl=$null;frontdeskUrl=$null}
        if ($name -eq 'untrusted-identity') { $state.taskId=[guid]::NewGuid().ToString(); $state.runDirectory=Join-Path $root $secret }
        [IO.File]::WriteAllText($manifest,($state | ConvertTo-Json),$utf8); [IO.File]::WriteAllText($runManifest,($state | ConvertTo-Json),$utf8)
        $target=$runManifest; if ($name -eq 'locked-task') { $target=$manifest }
        $holder=$null; if ($name -ne 'untrusted-identity') { $holder=[IO.File]::Open($target,'Open','Read','Read') }
        $before=Hash $target; $caught=$null
        try { & (Join-Path $copy 'Read-Stand.ps1') -TaskId $task -Finalize | Out-Null } catch { $caught=$_ } finally { if($holder){$holder.Dispose()} }
        Check ($null -ne $caught) 'Expected Read-Stand failure.'
        $events=Journal (Join-Path $taskRoot 'read-stand-errors.jsonl')
        Check ($events.Count -eq 1 -and $events[0].kind -eq 'read-primary' -and (Hash $target) -eq $before) 'Read failure log/target invalid.'
        if ($name -ne 'untrusted-identity') { Check ($events[0].targetPath -eq $target -and $events[0].phase -eq 'finalize-manifest' -and @($events[0].exceptions | Where-Object win32Code -eq 32).Count -gt 0) 'Finalize lost exact failed target/code.' }
        Check (-not (Test-Path -LiteralPath (Join-Path $root $secret))) 'Untrusted manifest selected log directory.'
        Record "Read-Stand $name logs only safe metadata in host-derived task directory" $events
    }
} finally { $env:LOCALAPPDATA=$beforeLocalData }
foreach($entry in $expected.GetEnumerator()) { Check ((Hash (Join-Path $LauncherDirectory $entry.Key)) -eq $entry.Value) 'Source changed during verification.' }
[IO.File]::WriteAllText((Join-Path $root 'result.json'),([pscustomobject]@{sources=$expected;checks=$proof.ToArray();runTopLevelExecuted=$false;nativeDockerOrCimExecuted=$false;realTaskTouched=$false} | ConvertTo-Json -Depth 12),$utf8)
Write-Host "Evidence: $root"
