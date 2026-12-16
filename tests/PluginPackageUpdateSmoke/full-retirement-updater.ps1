param([string]$Output = ('artifacts/full-retirement-updater/' + [guid]::NewGuid().ToString('N')), [string]$CaseRoot)
$ErrorActionPreference = 'Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
function Check($Value, [string]$Message) { if (!$Value) { throw $Message } }

if ($CaseRoot) {
    # This child executes a copied installer, never the real installed host/Task Scheduler.
    $CaseRoot = [IO.Path]::GetFullPath($CaseRoot)
    Check ([IO.File]::Exists((Join-Path $CaseRoot '.owned-retirement-fixture'))) 'Not an owned fixture.'
    $config = Get-Content (Join-Path $CaseRoot 'case.json') -Raw | ConvertFrom-Json
    Check ($config.source -ceq $source) 'Fixture source mismatch.'
    $env:BOY_SCOUT_RETIREMENT_FIXTURE_TRACE = Join-Path $CaseRoot 'trace.txt'
    function Trace([string]$Text) { [IO.File]::AppendAllText($env:BOY_SCOUT_RETIREMENT_FIXTURE_TRACE, $Text + "`n") }
    $env:BOY_SCOUT_UPDATE_SESSION = $env:BOY_SCOUT_VERIFY_SESSION
    $env:BOY_SCOUT_UPDATE_MODE = 'Exclusive'
    $env:TODOGRAPH_PLUGINS = Join-Path $CaseRoot 'artifacts/todo-graph/plugins'
    function Get-Command { param([string]$Name, $ErrorAction)
        if ($Name -ceq 'npm.cmd') { return [pscustomobject]@{Source=(Join-Path $CaseRoot 'scripts/prepare-host.ps1')} }
        Microsoft.PowerShell.Core\Get-Command $Name -ErrorAction $ErrorAction
    }
    function dotnet.exe { Trace 'runtimes'; 'Microsoft.NETCore.App 10.0.16 [own fixture]'; $global:LASTEXITCODE=0 }
    function New-ScheduledTaskTrigger { param([switch]$AtLogOn, $User); 'own-trigger' }
    function New-ScheduledTaskPrincipal { param($UserId, $LogonType, $RunLevel); 'own-principal' }
    function New-ScheduledTaskSettingsSet {
        param([switch]$StartWhenAvailable,[switch]$Hidden,[switch]$AllowStartIfOnBatteries,[switch]$DontStopIfGoingOnBatteries,
            $MultipleInstances,$RestartCount,$RestartInterval,$ExecutionTimeLimit); 'own-settings'
    }
    function New-ScheduledTaskAction { param($Execute,$Argument,$WorkingDirectory); 'own-action' }
    function Register-ScheduledTask { param($TaskName,$Action,$Trigger,$Settings,$Principal,$Description,[switch]$Force); Trace 'register' }
    function Start-ScheduledTask {
        param($TaskName); Trace 'start'
        $pair = Get-Content (Join-Path $CaseRoot ('artifacts/plugin-installation/' + $config.operation + '/retirement-state.json')) -Raw | ConvertFrom-Json
        if ($config.mode -eq 'recovery') {
            Check ($pair.State -ceq 'Restored' -and !$pair.ExecutionPossible) 'Recovery started before whole-pair restore.'
        } elseif ($config.mode -in @('success','start-failure')) {
            $child=Get-Content $pair.Replacement.Journal -Raw|ConvertFrom-Json
            Check ($pair.ExecutionPossible -and $child.ExecutionPossible -and $pair.State -ceq 'Starting') 'Start preceded durable pair execution intent.'
            Check (!(Test-Path -LiteralPath $pair.FencePath) -and (Test-Path -LiteralPath $pair.FenceArchive)) 'Execution intent did not archive pending fence.'
            Check (!(Test-Path -LiteralPath $pair.Destination)) 'Retired package is still active at Start.'
        }
        if ($config.mode -eq 'start-failure') { throw 'Own injected start failure after execution intent.' }
    }
    function Invoke-RestMethod {
        param($Uri,$TimeoutSec)
        if ($Uri.EndsWith('/api/health')) { return @{status='ok'} }
        if ($Uri.EndsWith('/api/plugins')) {
            $plugins = @(Get-ChildItem -LiteralPath $env:TODOGRAPH_PLUGINS -Directory | ForEach-Object {
                $manifest=Get-Content (Join-Path $_.FullName 'plugin.json') -Raw|ConvertFrom-Json
                $binding=Get-Content (Join-Path $_.FullName '.todograph-installation.json') -Raw|ConvertFrom-Json
                @{id=$manifest.id;version=$manifest.version;ownerProjectId=$binding.projectId}
            })
            return @{plugins=$plugins;errors=@()}
        }
        throw "Unexpected HTTP in owned fixture: $Uri"
    }
    function Invoke-WebRequest { param($Uri,[switch]$UseBasicParsing,$TimeoutSec); @{StatusCode=200} }
    $arguments = @{SessionId=$env:BOY_SCOUT_VERIFY_SESSION}
    if ($config.mode -in @('recovery','recovery-executed')) {
        $arguments.RecoverCoordinatedRetirement = Join-Path $CaseRoot ('artifacts/plugin-installation/' + $config.operation + '/retirement-state.json')
    } else {
        $arguments += @{UpdatePlugin=$true;PluginPackagePath=(Join-Path $CaseRoot 'next-provider');PreviousPluginPackagePath=(Join-Path $CaseRoot 'original-provider');ExpectedPluginVersion='1.0.0';
            RestartPluginId='replacement-proof';RestartPluginVersion='1.0.0';RestartDependencyId='retired-proof';RestartDependencyVersion='1.0.0';RestartOperationId=[guid]::ParseExact($config.operation,'N');
            RetirePluginId='retired-proof';ExpectedRetiredPluginVersion='1.0.0';RetiredPreviousPluginPackagePath=(Join-Path $CaseRoot 'original-engine')}
    }
    $failure=$null; $held=$null
    try {
        if ($config.mode -eq 'move-failure') {
            $held=[IO.File]::Open((Join-Path $env:TODOGRAPH_PLUGINS 'retired-proof/fixture.dll'),[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
        }
        & (Join-Path $CaseRoot 'scripts/install-todograph-autostart.ps1') @arguments
    } catch { $failure=$_.Exception.Message } finally { if ($held) { $held.Dispose() } }
    $events = @(Get-Content $env:BOY_SCOUT_RETIREMENT_FIXTURE_TRACE -ErrorAction SilentlyContinue)
    $elevatedArguments=Get-Content (Join-Path $CaseRoot 'elevation.json') -Raw|ConvertFrom-Json
    $expectedFailure = $config.mode -notin @('success','recovery')
    Check ([bool]$failure -eq $expectedFailure) ("Unexpected outcome in " + $config.mode + ': ' + $failure)
    if ($config.mode -in @('prepare-failure','admission-refused','recovery-executed')) {
        Check ('stop' -cnotin $events -and 'start' -cnotin $events) 'Refused preflight affected host lifecycle.'
    } else {
        Check ($events.IndexOf('prepare') -lt $events.IndexOf('admit')) 'Native admission preceded host preparation.'
        Check ($events.IndexOf('admit') -lt $events.IndexOf('stop')) 'Stop preceded native admission.'
    }
    if ($config.mode -eq 'admission-refused') { Check ('cancel' -cin $events) 'Lost/refused admission was not reconciled/cancelled.' }
    if ($config.mode -in @('success','move-failure','start-failure','recovery')) {
        Check (@($events|Where-Object {$_ -ceq 'start'}).Count -eq 1) 'Expected exactly one guarded start, not a replay or an untested restart.'
    }
    if ($config.mode -notin @('recovery','recovery-executed')) {
        Check ('-RetirePluginId retired-proof' -cin $elevatedArguments -and '-ExpectedRetiredPluginVersion 1.0.0' -cin $elevatedArguments -and
            @($elevatedArguments|Where-Object {$_ -like '-RetiredPreviousPluginPackagePath *original-engine*'}).Count -eq 1) 'Retirement payload was lost across elevation.'
    } else {
        Check (@($elevatedArguments|Where-Object {$_ -like '-RecoverCoordinatedRetirement *retirement-state.json*'}).Count -eq 1) 'Original recovery journal was lost across elevation.'
    }
    if ($config.mode -in @('success','start-failure','recovery-executed')) {
        Check (!(Test-Path -LiteralPath (Join-Path $env:TODOGRAPH_PLUGINS 'retired-proof'))) 'Post-execution rollback restored retired code.'
        $next=Get-Content (Join-Path $env:TODOGRAPH_PLUGINS 'replacement-proof/plugin.json') -Raw|ConvertFrom-Json
        Check ($next.version -ceq '2.0.0') 'Command-only replacement did not remain published.'
    } else {
        foreach ($id in @('retired-proof','replacement-proof')) {
            $manifest=Get-Content (Join-Path $env:TODOGRAPH_PLUGINS ($id+'/plugin.json')) -Raw|ConvertFrom-Json
            Check ($manifest.version -ceq '1.0.0') 'Original pair not preserved/restored.'
        }
    }
    foreach ($id in @('retired-proof','replacement-proof')) {
        $where=if ($id -eq 'retired-proof' -and $config.mode -in @('success','start-failure','recovery-executed')) {
            Join-Path $CaseRoot ('artifacts/plugin-installation/'+$config.operation+'/retired-installed')
        } else { Join-Path $env:TODOGRAPH_PLUGINS $id }
        Check ([IO.File]::ReadAllText((Join-Path $where 'runtime/intent.data')) -ceq ('Original UUID/history '+$id)) 'Original history was lost.'
    }
    [pscustomobject]@{passed=$true;mode=$config.mode;events=$events;expectedFailure=$failure;productionTouched=$false;osAndNativeAdmissionMocked=$true} |
        ConvertTo-Json -Depth 6 | Set-Content (Join-Path $CaseRoot 'result.json') -Encoding utf8
    Write-Host ('PASS full installer owned wiring: '+$config.mode)
    exit 0
}

$root=[IO.Path]::GetFullPath($Output)
Check (!(Test-Path -LiteralPath $root)) 'Choose a new owned output.'
[IO.Directory]::CreateDirectory($root)|Out-Null
$template=Join-Path $root 'templates'
& (Join-Path $PSScriptRoot 'coordinated-retirement.ps1') -Output $template -CommandOnly *> (Join-Path $root 'template-check.log')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
foreach ($mode in @('success','prepare-failure','admission-refused','move-failure','start-failure','recovery','recovery-executed')) {
    $case=Join-Path $root $mode; [IO.Directory]::CreateDirectory((Join-Path $case 'scripts'))|Out-Null
    [IO.File]::WriteAllText((Join-Path $case '.owned-retirement-fixture'),'No production lifecycle or package execution')
    foreach ($name in @('original-engine','original-provider','next-provider')) { Copy-Item (Join-Path $template ('success/'+$name)) (Join-Path $case $name) -Recurse }
    [IO.Directory]::CreateDirectory((Join-Path $case 'artifacts/todo-graph'))|Out-Null
    Copy-Item (Join-Path $template 'success/installed') (Join-Path $case 'artifacts/todo-graph/plugins') -Recurse
    foreach ($name in @('todograph-plugin-installation.ps1','todograph-plugin-update.ps1','todograph-plugin-retirement.ps1')) { Copy-Item (Join-Path $source ('scripts/'+$name)) (Join-Path $case ('scripts/'+$name)) }
    $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0);$listener.Start();$port=$listener.LocalEndpoint.Port;$listener.Stop()
    # Only redirect literal production port in the copied orchestration. All admissions,
    # paths, validators, journals, publication/restore and exception branches are unchanged.
    $installer=[IO.File]::ReadAllText((Join-Path $source 'scripts/install-todograph-autostart.ps1')).Replace('5207',[string]$port)
    [IO.File]::WriteAllText((Join-Path $case 'scripts/install-todograph-autostart.ps1'),$installer)
    [IO.Directory]::CreateDirectory((Join-Path $case 'src/AppHost'))|Out-Null
    [IO.File]::WriteAllText((Join-Path $case 'src/AppHost/AppHost.csproj'),'Own inert required-path marker')
    [IO.File]::WriteAllText((Join-Path $case 'scripts/run-todograph-api-background.ps1'),'throw "Never execute runner in fixture"')
    [IO.File]::WriteAllText((Join-Path $case 'scripts/todograph-administrator.ps1'),'function Invoke-TodoGraphAdministrator { param($ScriptPath,$ScriptArguments); Trace "elevation"; $ScriptArguments|ConvertTo-Json|Set-Content (Join-Path ([IO.Path]::GetDirectoryName($env:BOY_SCOUT_RETIREMENT_FIXTURE_TRACE)) "elevation.json") -Encoding utf8 }')
    [IO.File]::WriteAllText((Join-Path $case 'scripts/todograph-opencode.ps1'),'function Remove-TodoGraphLegacyOpenCode { param($RepositoryRoot); Trace "legacy-preflight" }')
    [IO.File]::WriteAllText((Join-Path $case 'scripts/remove-todograph-autostart.ps1'),'param([switch]$PreserveOpenCodeServer,$SessionId); Trace "stop"')
    [IO.File]::WriteAllText((Join-Path $case 'scripts/migrate-workshop.ps1'),'param($RepositoryRoot); Trace "migration"')
    [IO.File]::WriteAllText((Join-Path $case 'scripts/todograph-restart-admission.ps1'),@'
function Enter-TodoGraphRestartAdmission {
    param($HostDll,$SessionId,$OperationId,$PluginId,$Version,$SecondPluginId,$SecondVersion,[switch]$RetirementRecovery)
    Check ($OperationId.ToString('N') -ceq $config.operation -and $SessionId -ceq $env:BOY_SCOUT_VERIFY_SESSION -and
        $PluginId -ceq 'replacement-proof' -and $Version -ceq '1.0.0' -and $SecondPluginId -ceq 'retired-proof' -and $SecondVersion -ceq '1.0.0') 'Wrong original pair/UUID/session.'
    Check ([bool]$RetirementRecovery -eq ($config.mode -eq 'recovery')) 'Wrong native recovery action.'
    Trace 'admit'
    if ($config.mode -eq 'admission-refused') { throw 'Own unconfirmed native admission.' }
}
function Undo-TodoGraphRestartAdmission { param($HostDll,$SessionId,$OperationId); Trace 'cancel' }
'@)
    [IO.File]::WriteAllText((Join-Path $case 'scripts/prepare-host.ps1'),@'
param([Parameter(ValueFromRemainingArguments=$true)][string[]]$Arguments)
Trace 'prepare'
if ($config.mode -eq 'prepare-failure') { throw 'Own host preparation failure.' }
$index=[Array]::IndexOf($Arguments,'-Output'); Check ($index -ge 0) 'No staging output.'
$stage=$Arguments[$index+1]; [IO.Directory]::CreateDirectory((Join-Path $stage 'wwwroot'))|Out-Null
foreach ($file in @('TodoGraph.Api.dll','TodoGraph.Api.deps.json','wwwroot/index.html')) { [IO.File]::WriteAllText((Join-Path $stage $file),'Own inert host file, never executed') }
[IO.File]::WriteAllText((Join-Path $stage 'TodoGraph.Api.runtimeconfig.json'),' {"runtimeOptions":{"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.16"}]}}')
$global:LASTEXITCODE=0
'@)
    $operation=[guid]::NewGuid()
    if ($mode -in @('recovery','recovery-executed')) {
        . (Join-Path $source 'scripts/todograph-plugin-installation.ps1')
        . (Join-Path $source 'scripts/todograph-plugin-update.ps1')
        . (Join-Path $source 'scripts/todograph-plugin-retirement.ps1')
        $oldMode=$env:BOY_SCOUT_UPDATE_MODE; $env:BOY_SCOUT_UPDATE_MODE='Exclusive'
        try {
            $installed=Join-Path $case 'artifacts/todo-graph/plugins';$transaction=Join-Path $case ('artifacts/plugin-installation/'+$operation.ToString('N'))
            $next=New-TodoGraphPluginUpdate -PackagePath (Join-Path $case 'next-provider') -PreviousPackagePath (Join-Path $case 'original-provider') -ExpectedVersion '1.0.0' -InstalledDirectory $installed -TransactionDirectory $transaction
            $pair=New-TodoGraphCoordinatedRetirement -Replacement $next -RetiredId 'retired-proof' -ExpectedRetiredVersion '1.0.0' -RetiredOriginalPackage (Join-Path $case 'original-engine') -OperationId $operation
            Install-TodoGraphCoordinatedRetirement $pair
            if ($mode -eq 'recovery-executed') {
                # Persist execution uncertainty without executing any package code.
                $pair.ExecutionPossible=$true;Save-TodoGraphPluginUpdate $pair 'Starting'
            }
        } finally { $env:BOY_SCOUT_UPDATE_MODE=$oldMode }
    }
    @{source=$source;mode=$mode;operation=$operation.ToString('N')}|ConvertTo-Json|Set-Content (Join-Path $case 'case.json') -Encoding utf8
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -CaseRoot $case
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
@{passed=$true;copiedActualInstaller=$true;onlyPortRedirected=$true;actualPackageHelpers=$true;osNativeAndBuildMocked=$true;productionTouched=$false}|
    ConvertTo-Json|Set-Content (Join-Path $root 'result.json') -Encoding utf8
Write-Host ('PASS full updater orchestration / owned inert packages / no production commands: '+$root)
