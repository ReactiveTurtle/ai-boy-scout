$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
# Only owned filesystem fixtures; no deployment. Simulate the production wrapper's
# lock assertion inside this test process, never call its production entrypoint.
$prior = $env:BOY_SCOUT_UPDATE_SESSION
$env:BOY_SCOUT_UPDATE_SESSION = $env:BOY_SCOUT_VERIFY_SESSION
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-update.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-baseline.ps1')
$root = Join-Path (Get-Location) ('artifacts/plugin-baseline-registration/' + [Guid]::NewGuid().ToString('N'))
$checks = [Collections.Generic.List[string]]::new()
function Check([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message } }
function Refuses([string]$Label, [scriptblock]$Action, [string]$Expected) {
    try { $null = & $Action } catch { if ($_.Exception.Message -notmatch $Expected) { throw "Wrong refusal for ${Label}: $($_.Exception.Message)" }; $checks.Add($Label); return }
    throw "Accepted unsafe registration: $Label"
}
function Fixture([string]$Name) {
    $path = Join-Path $root $Name; $package = Join-Path $path 'original'; $catalog = Join-Path $path 'installed'; $installed = Join-Path $catalog 'baseline-proof'
    [IO.Directory]::CreateDirectory($package) | Out-Null
    [IO.File]::WriteAllText((Join-Path $package 'plugin.json'), '{"id":"baseline-proof","name":"Owned baseline fixture","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"proof.dll","contributions":[]}')
    [IO.File]::WriteAllText((Join-Path $package 'proof.dll'), 'Not an executable assembly: filesystem fixture only.')
    [IO.Directory]::CreateDirectory($installed) | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $package -File) { [IO.File]::Copy($file.FullName, (Join-Path $installed $file.Name)) }
    [IO.Directory]::CreateDirectory((Join-Path $installed 'state/empty')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $installed 'pending-user.dll'), 'user data despite extension')
    [IO.File]::WriteAllText((Join-Path $installed 'disabled'), 'exact disabled bytes')
    return @{ PackagePath=$package; InstalledDirectory=$catalog; BaselineDirectory=(Join-Path $path 'baselines'); PluginId='baseline-proof' }
}
try {
    foreach ($file in @('scripts/todograph-plugin-baseline.ps1', 'scripts/register-bundled-plugin-baselines.ps1', 'scripts/publish-plugins.ps1')) {
        $parseTokens=$null; $parseErrors=$null
        $null = [Management.Automation.Language.Parser]::ParseFile((Join-Path (Get-Location) $file), [ref]$parseTokens, [ref]$parseErrors)
        Check ($parseErrors.Count -eq 0) ($parseErrors | Out-String)
    }
    $f=Fixture 'global'; $installed=Join-Path $f.InstalledDirectory $f.PluginId
    $before=@{}; foreach ($file in Get-TodoGraphPluginFiles $installed) { $before[$file]=(Get-FileHash -LiteralPath $file).Hash }
    $r=Register-TodoGraphBundledBaseline @f
    Check ($r.state -ceq 'Completed') 'Registration not completed.'
    foreach ($file in $before.Keys) { Check ((Get-FileHash -LiteralPath $file).Hash -ceq $before[$file]) 'Existing installed file changed.' }
    Check ([IO.Directory]::Exists((Join-Path $installed 'state/empty'))) 'Empty data directory lost.'
    Check (-not [IO.File]::Exists((Join-Path $r.package 'pending-user.dll'))) 'User data became managed code.'
    Check (-not [IO.File]::Exists((Join-Path $r.package '.todograph-installation.json'))) 'Original baseline contains ownership.'
    $metadata=Join-Path $installed '.todograph-installation.json'; $bytes=[IO.File]::ReadAllText($metadata)
    $replay=Register-TodoGraphBundledBaseline @f
    Check ($replay.registeredAt -ceq $r.registeredAt -and [IO.File]::ReadAllText($metadata) -ceq $bytes) 'Replay replaced receipt/binding.'
    $checks.Add('global registration/data/extensions/empty dirs/disabled/replay preserved')
    [IO.File]::WriteAllText((Join-Path $r.package 'proof.dll'), 'tampered baseline')
    Refuses 'tampered durable baseline' { Register-TodoGraphBundledBaseline @f } 'baseline was modified'
    $f=Fixture 'changed-code'; [IO.File]::WriteAllText((Join-Path $f.InstalledDirectory 'baseline-proof/proof.dll'), 'modified installed code')
    Refuses 'changed installed code before metadata' { Register-TodoGraphBundledBaseline @f } 'managed file differs'
    Check (-not [IO.File]::Exists((Join-Path $f.InstalledDirectory 'baseline-proof/.todograph-installation.json'))) 'Refusal created ownership.'
    $f=Fixture 'project'; $metadata=Join-Path $f.InstalledDirectory 'baseline-proof/.todograph-installation.json'
    [IO.File]::WriteAllText($metadata, '{"projectId":"11111111-1111-1111-1111-111111111111","projectName":"Keep project"}')
    $bytes=[IO.File]::ReadAllText($metadata)
    Refuses 'project ownership is not globalized' { Register-TodoGraphBundledBaseline @f } 'cannot change existing project'
    Check ([IO.File]::ReadAllText($metadata) -ceq $bytes) 'Project ownership changed.'
    $f=Fixture 'source-forged-binding'; [IO.File]::WriteAllText((Join-Path $f.PackagePath '.todograph-installation.json'), '{"projectId":null}')
    Refuses 'source cannot supply ownership' { Register-TodoGraphBundledBaseline @f } 'cannot supply host'
    $f=Fixture 'unknown'; $f.PluginId='not-installed'
    Refuses 'no new ID installation' { Register-TodoGraphBundledBaseline @f } 'already installed ID'
    $f=Fixture 'overlap'; $f.BaselineDirectory=Join-Path $f.PackagePath 'store'
    Refuses 'source/store overlap' { Register-TodoGraphBundledBaseline @f } 'must not overlap'
    $f=Fixture 'interrupted'; $r=Register-TodoGraphBundledBaseline @f
    $receipt=Join-Path (Split-Path -Parent $r.package) 'registration.json'; $record=[IO.File]::ReadAllText($receipt) | ConvertFrom-Json
    $record.state='Prepared'; [IO.File]::WriteAllText($receipt, ($record | ConvertTo-Json -Depth 5))
    [IO.File]::Delete((Join-Path $f.InstalledDirectory 'baseline-proof/.todograph-installation.json'))
    Check ((Register-TodoGraphBundledBaseline @f).state -ceq 'Completed') 'Pre-write interruption not resumed.'
    $checks.Add('durable prepared intent resumes without code/data replacement')
    $env:BOY_SCOUT_UPDATE_SESSION=$null
    Refuses 'missing deployment lock' { Register-TodoGraphBundledBaseline @f } 'requires update then'
    [IO.File]::WriteAllText((Join-Path $root 'result.json'), (@{ passed=$true; checks=@($checks); executableCodeLoaded=$false; productionUnchanged=$true } | ConvertTo-Json -Depth 5))
    Write-Output "PASS bundled baseline registration filesystem guards/preservation/replay/recovery: $root"
} finally { $env:BOY_SCOUT_UPDATE_SESSION=$prior }
