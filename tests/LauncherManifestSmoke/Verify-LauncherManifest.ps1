param(
    [string]$LauncherDirectory = 'C:\projects\service-management\.todograph\launch\local-stand'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the original scripts/invoke-verify.ps1.' }

# These are reviewed source snapshots, NOT a general evaluator for agent-edited scripts.
# A source change requires another review before updating this explicit execution allowlist.
$approved = [ordered]@{
    'Run-Stand.ps1' = 'BFC93CC26444FA6097D23CAE06F1A6FB995D26F16A8B2497BA8BFFFBE1E5D73A'
    'Read-Stand.ps1' = 'DC67854FF56C5CEBBE5B952AEB2AC261FBEBE19E80C2123A9C60430936C536AB'
    'Write-StandJsonAtomically.ps1' = '6982B8FBB5ACE43D957E1B5D9F3733776DF5461C6DF5D425F237C7E0D662016B'
}
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$root = Join-Path $repository ('artifacts\launcher-manifest\' + [guid]::NewGuid().ToString('N'))
$fixtureProject = Join-Path $root 'fixture-project'
$copyDirectory = Join-Path $fixtureProject '.todograph\launch\local-stand'
[IO.Directory]::CreateDirectory($copyDirectory) | Out-Null
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$checks = [Collections.Generic.List[object]]::new()
$snapshots = [Collections.Generic.List[object]]::new()
function Check([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message } }
function Passed([string]$Name, $Details) {
    $script:checks.Add([pscustomobject]@{ name=$Name; details=$Details })
    Write-Host "PASS: $Name"
}
function Hash([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Rejected([scriptblock]$Action, [string]$Expected) {
    $caught=$null
    try { & $Action | Out-Null } catch { $caught=$_ }
    Check ($null -ne $caught) "Expected rejection: $Expected"
    Check ($caught.Exception.ToString().Contains($Expected)) "Unexpected rejection; expected $Expected, got $($caught.Exception.GetType().Name)."
    return $caught
}
function Assert-SourcesUnchanged {
    foreach ($entry in $script:approved.GetEnumerator()) {
        Check ((Hash (Join-Path $LauncherDirectory $entry.Key)) -eq $entry.Value) "Source changed; evidence is stale: $($entry.Key)"
    }
}

foreach ($entry in $approved.GetEnumerator()) {
    $original=Join-Path $LauncherDirectory $entry.Key
    $bytes=[IO.File]::ReadAllBytes($original)
    $sha=[Security.Cryptography.SHA256]::Create()
    try { $digest=([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-','') } finally { $sha.Dispose() }
    Check ($digest -eq $entry.Value) "Source needs review, not automatic approval: $original"
    $copy=Join-Path $copyDirectory $entry.Key
    [IO.File]::WriteAllBytes($copy,$bytes)
    $tokens=$null; $errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseInput($utf8.GetString($bytes),[ref]$tokens,[ref]$errors)
    Check ($errors.Count -eq 0) "PowerShell syntax failure: $($entry.Key)"
    $snapshots.Add([pscustomobject]@{path=$original;sha256=$digest;copy=$copy})
    if ($entry.Key -eq 'Run-Stand.ps1') { $runAst=$ast }
}
Assert-SourcesUnchanged
Passed 'Reviewed original source SHA and syntax; private copies are byte-identical' $snapshots.ToArray()

# Do NOT invoke Run-Stand top-level. Only its reviewed Save-State function is imported.
$save=@($runAst.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Save-State'},$false))
Check ($save.Count -eq 1) 'Expected one Save-State function.'
. (Join-Path $copyDirectory 'Write-StandJsonAtomically.ps1')
$diagnostics=$runAst.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Write-StandFailure'},$false)
. ([scriptblock]::Create($diagnostics.Extent.Text))
. ([scriptblock]::Create($save[0].Extent.Text))
$taskId=[guid]::NewGuid(); $runId='fixture123456'
$localData=Join-Path $root 'local-appdata'
$runDirectory=Join-Path $localData ('Temp\opencode\sm-todograph-'+$taskId.ToString('N')+'-'+$runId)
$taskRoot=Join-Path $fixtureProject ('.todograph\runtime\stands\'+$taskId.ToString('N'))
[IO.Directory]::CreateDirectory($runDirectory) | Out-Null
[IO.Directory]::CreateDirectory($taskRoot) | Out-Null
$manifestPath=Join-Path $taskRoot 'stand.json'
$runManifest=Join-Path $runDirectory 'stand.json'
$unicodeLabel=([string][char]0x0422)+[char]0x0435+[char]0x0441+[char]0x0442
$created=[datetime]::UtcNow
$record=[pscustomobject]@{pid=123456789;role='fixture-only';createdAt=$created.ToString('o');executable='fixture.exe'}
$state=[pscustomobject]@{
    schemaVersion=1;projectId=[guid]::NewGuid().ToString();taskId=$taskId.ToString();runId=$runId
    worktree=(Join-Path $fixtureProject 'fake-worktree');state='building';runDirectory=$runDirectory;manifestPath=$manifestPath
    processes=@($record);ui=$null;api=$null;internalApi=$null;appUrl=$null;frontdeskUrl=$null;cleanup=$null;label=$unicodeLabel
}
Save-State
Check ((Hash $manifestPath) -eq (Hash $runManifest)) 'Save-State did not write both manifests.'
$firstBytes=[IO.File]::ReadAllBytes($manifestPath)
Check (-not ($firstBytes.Length -ge 3 -and $firstBytes[0] -eq 239 -and $firstBytes[1] -eq 187 -and $firstBytes[2] -eq 191)) 'Unexpected UTF-8 BOM.'
Check ((($utf8.GetString($firstBytes)) | ConvertFrom-Json).label -ceq $unicodeLabel) 'Unicode manifest content changed.'
$state.state='starting'; Save-State
Check (([IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json).state -eq 'starting') 'Manifest replace failed.'
Passed 'Actual Save-State creates/replaces both private JSON manifests, preserving Unicode and identity' @{taskId=$taskId;manifest=$manifestPath}

# Use the same sharing expression as the reviewed Read-Stand stream open.
$reader=[IO.File]::Open($manifestPath,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
try {
    $state.state='ready'; Save-State
    $oldReader=[IO.StreamReader]::new($reader,$utf8)
    try { $old=$oldReader.ReadToEnd() | ConvertFrom-Json } finally { $oldReader.Dispose() }
    $new=[IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    Check ($old.state -eq 'starting' -and $new.state -eq 'ready') 'Reader snapshot/atomic replacement failed.'
} finally { $reader.Dispose() }
Passed 'Read-Stand sharing permits atomic replacement; old handle/new path see complete different snapshots' $null

Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Threading.Tasks;
public sealed class ManifestTimedReader : IDisposable {
    private readonly FileStream stream;
    public ManifestTimedReader(string path) { stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
    public Task ReleaseAfter(int milliseconds) { return Task.Run(async () => { await Task.Delay(milliseconds); stream.Dispose(); }); }
    public void Dispose() { stream.Dispose(); }
}
'@
$holder=[ManifestTimedReader]::new($manifestPath)
try {
    $release=$holder.ReleaseAfter(150)
    Write-StandJsonAtomically $manifestPath ($state | ConvertTo-Json -Depth 10)
    $null=$release.GetAwaiter().GetResult()
} finally { $holder.Dispose() }
Passed 'Actual read-only helper retries a temporary sharing conflict without target fallback' $null

$before=Hash $manifestPath
$holder=[IO.File]::Open($manifestPath,'Open','Read',[IO.FileShare]::Read)
try {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $failure=Rejected { Write-StandJsonAtomically $manifestPath '{"state":"must-not-win"}' } 'Atomic manifest write failed'
    $timer.Stop()
    $cause=$failure.Exception
    while ($cause.InnerException) { $cause=$cause.InnerException }
    $code=$cause.HResult -band 65535
    Check ($code -in @(32,1175)) 'Unexpected controlled replace error code.'
    Check ($failure.Exception.ToString().Contains($manifestPath)) 'Failure omitted target path.'
    Check ((Hash $manifestPath) -eq $before) 'Permanent sharing conflict destroyed the target.'
} finally { $holder.Dispose() }
Check (@(Get-ChildItem -LiteralPath $taskRoot -Filter '*.tmp' -File).Count -eq 0) 'Temporary writer file leaked.'
Passed 'Permanent sharing conflict preserves target, cause/code/path and removes only own temporary file' @{win32=$code;elapsedMs=$timer.ElapsedMilliseconds;policy='existing helper: 40 attempts/50ms, not RepairFileTools 500ms'}

# Execute the reviewed Read-Stand COPY, with all external inspections replaced by strict synthetic functions.
# It has no process start/stop operations; the original scripts and real TaskId are never invoked.
$readCopy=Join-Path $copyDirectory 'Read-Stand.ps1'
$fixtureInspections=[pscustomobject]@{Process=$null;Containers=@();DockerExit=0;DockerCalls=0;CimCalls=0}
function Get-CimInstance {
    param([string]$ClassName,[string]$Filter)
    Check ($ClassName -eq 'Win32_Process' -and $Filter -eq "ProcessId=$($record.pid)") 'Unexpected CIM probe.'
    $fixtureInspections.CimCalls++
    return $fixtureInspections.Process
}
function docker {
    Check (($args -join '|') -eq "ps|-aq|--filter|label=sm.worktree.run=$runId|--filter|label=sm.todograph.task=$taskId") 'Unexpected Docker command; real Docker must not execute.'
    $fixtureInspections.DockerCalls++
    Set-Variable -Name LASTEXITCODE -Value $fixtureInspections.DockerExit -Scope 1
    return $fixtureInspections.Containers
}
Check ((Get-Command docker).CommandType -eq 'Function' -and (Get-Command Get-CimInstance).CommandType -eq 'Function') 'Synthetic inspections were not installed.'
$previousLocalData=$env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA=$localData
    $before=Hash $manifestPath
    $read=(& $readCopy -TaskId $taskId) | ConvertFrom-Json
    Check ($read.state -eq 'ready' -and $read.taskId -eq $taskId.ToString() -and $read.aliveProcessIds.Count -eq 0 -and (Hash $manifestPath) -eq $before) 'Read-only inspection mutated manifest or returned wrong identity.'
    Passed 'Actual Read-Stand copy inspects without mutation; Docker/CIM are synthetic, not invoked' $null

    $state.taskId=[guid]::NewGuid().ToString(); Save-State
    $null=Rejected { & $readCopy -TaskId $taskId } 'Task manifest identity differs'
    $state.taskId=$taskId.ToString(); Save-State
    $state.manifestPath=Join-Path $taskRoot 'foreign.json'; Save-State
    $null=Rejected { & $readCopy -TaskId $taskId } 'Task manifest identity differs'
    $state.manifestPath=$manifestPath; Save-State
    $lease=[IO.File]::Open((Join-Path $taskRoot 'owner.lock'),'OpenOrCreate','ReadWrite','None')
    try {
        $locked=Rejected { & $readCopy -TaskId $taskId -Finalize } ''
        $cause=$locked.Exception; while ($cause.InnerException) { $cause=$cause.InnerException }
        Check (($cause.HResult -band 65535) -eq 32) 'Expected owner lease sharing violation.'
    } finally { $lease.Dispose() }
    Passed 'Finalize refuses wrong task/path identity and held owner lease before mutation' $null

    $artifactRoot=Join-Path $runDirectory 'artifacts\nested'
    [IO.Directory]::CreateDirectory($artifactRoot) | Out-Null
    $privateConfig=Join-Path $artifactRoot 'appsettings.Development.json'
    $retained=Join-Path $artifactRoot 'keep.txt'
    [IO.File]::WriteAllText($privateConfig,'{"fixture":true}',$utf8)
    [IO.File]::WriteAllText($retained,'keep',$utf8)
    $before=Hash $manifestPath
    $fixtureInspections.Process=[pscustomobject]@{CreationDate=$created;ExecutablePath=$record.executable}
    $null=Rejected { & $readCopy -TaskId $taskId -Finalize } 'Stop this task via its TodoGraph stop URL'
    $fixtureInspections.Process=$null; $fixtureInspections.Containers=@('fixture-container-not-real')
    $null=Rejected { & $readCopy -TaskId $taskId -Finalize } 'Stop this task via its TodoGraph stop URL'
    $fixtureInspections.Containers=@(); $fixtureInspections.DockerExit=1
    $null=Rejected { & $readCopy -TaskId $taskId -Finalize } 'Cannot inspect nginx ownership'
    $fixtureInspections.DockerExit=0
    Check ((Hash $manifestPath) -eq $before -and (Test-Path -LiteralPath $privateConfig)) 'Failed Finalize changed manifest/config.'
    $state.runDirectory=Join-Path $root 'unrelated-private-directory'; Save-State
    $null=Rejected { & $readCopy -TaskId $taskId -Finalize } 'Private artifact directory does not match the task'
    $state.runDirectory=$runDirectory; Save-State
    Passed 'Finalize preserves artifacts on live owned process/container, unknown Docker or foreign run directory' $null

    # Same PID with a different birth time is not the recorded process.
    $fixtureInspections.Process=[pscustomobject]@{CreationDate=$created.AddSeconds(1);ExecutablePath=$record.executable}
    $cleaned=(& $readCopy -TaskId $taskId -Finalize) | ConvertFrom-Json
    Check ($cleaned.state -eq 'cleaned' -and $null -ne $cleaned.cleanup -and -not (Test-Path -LiteralPath $privateConfig) -and (Test-Path -LiteralPath $retained)) 'Successful Finalize did not clean exactly the fixture config.'
    Check ((Hash $runManifest) -eq (Hash $manifestPath)) 'Finalize manifests diverged.'
    Passed 'Finalize rejects PID reuse as ownership, cleans only fixture appsettings and writes both cleanup manifests' @{cimCalls=$fixtureInspections.CimCalls;dockerCalls=$fixtureInspections.DockerCalls;externalNativeCommands=0}
} finally { $env:LOCALAPPDATA=$previousLocalData }
Assert-SourcesUnchanged
$result=[pscustomobject]@{
    session=$env:BOY_SCOUT_VERIFY_SESSION;root=$root;sources=$snapshots.ToArray();checks=$checks.ToArray()
    originalSourcesUnchanged=$true;runStandTopLevelExecuted=$false;realDockerExecuted=$false;realTaskMutated=$false
    limitation='Reviewed current snapshots only. No proof of historical target/HResult/holder, application readiness, or safe execution of future edited scripts.'
}
[IO.File]::WriteAllText((Join-Path $root 'result.json'),($result | ConvertTo-Json -Depth 12),$utf8)
Write-Host "Evidence: $root"
