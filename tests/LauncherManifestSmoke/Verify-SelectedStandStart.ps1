$ErrorActionPreference = 'Stop'
$draft = Join-Path $PSScriptRoot '../../.agent-work/tasks/separate-application-services/launch-draft'
$run = Join-Path $draft 'Run-Stand.ps1'
$resolve = Join-Path $draft 'Resolve-StandComposition.ps1'
$writeNginx = Join-Path $draft 'Write-NginxConfig.ps1'

function ParseScript([string]$Path) {
    $tokens = $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw ($errors -join "`n") }
    return $ast
}
function Same($Actual, $Expected, [string]$Label) {
    if (($Actual -join ',') -cne ($Expected -join ',')) {
        throw "${Label}: expected [$($Expected -join ',')], got [$($Actual -join ',')]."
    }
}

$runAst = ParseScript $run
$buildAst = ParseScript (Join-Path $draft 'Build-Stand.ps1')
$null = ParseScript $writeNginx
$markers = @('Start-SelectedHosts', 'Test-SelectedHosts')
foreach ($name in $markers) {
    $body = $runAst.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name}, $false)
    . ([scriptblock]::Create($body.Extent.Text))
}
$buildLoop = $buildAst.Find({param($node) $node -is [Management.Automation.Language.ForEachStatementAst] -and $node.Condition.Extent.Text -eq '$plan.Components'}, $false)
$buildSelection = [scriptblock]::Create($buildLoop.Extent.Text)

# Production selection logic, synthetic build/process/HTTP edges. Never run a valid top-level launcher here.
function Run-Logged([string]$Name, [string]$Executable, [string]$Arguments, [string]$Directory) {
    $script:buildCalls += $Name
}
function Child([string]$Component) {
    $script:childCalls += $Component
    return $script:childCalls.Count
}
function Host-Listener([int]$ProcessId, [string]$Name, [string]$Role) {
    $script:listeners += "$ProcessId/$Name/$Role"
    return [pscustomobject]@{pid=$ProcessId; port=(10000+$ProcessId)}
}
function Save-State { $script:stateSaves++ }
function Probe([string]$Component, [string]$Url, [bool]$ThroughNginx) {
    $script:probes += "$Component/$ThroughNginx/$Url"
}

$root = Join-Path $env:LOCALAPPDATA ('Temp/opencode/selected-launch-test-'+[guid]::NewGuid().ToString('N'))
try {
    $worktree = [IO.Directory]::CreateDirectory((Join-Path $root 'worktree')).FullName
    $runDirectory = [IO.Directory]::CreateDirectory((Join-Path $root 'output')).FullName
    $artifacts = Join-Path $runDirectory 'artifacts'
    $rejected = $false
    try { & $run -Worktree $worktree -ProjectId ([guid]::NewGuid()) -TaskId ([guid]::NewGuid()) -Components @('PublicApi','ExtranetWeb') }
    catch {
        if ($_.Exception.Message -notlike '*ExtranetWeb requires ExtranetApi*') { throw }
        $rejected = $true
    }
    if (-not $rejected) { throw 'The actual launcher did not reject the incomplete selection.' }

    foreach ($case in @(
        @{selected=@('ExtranetApi'); builds=@('ExtranetApi-restore','ExtranetApi-build'); hosts=@('ExtranetApi'); fields=@('api'); viaNginx=@()},
        @{selected=@('PublicApi','InternalApi'); builds=@('InternalApi-restore','InternalApi-build','PublicApi-restore','PublicApi-build'); hosts=@('InternalApi','PublicApi'); fields=@('internalApi','publicApi'); viaNginx=@()},
        @{selected=@('ExtranetWeb','ExtranetApi'); builds=@('ExtranetApi-restore','ExtranetApi-build','ui-build'); hosts=@('ExtranetApi','UI'); fields=@('api','ui'); viaNginx=@('UI','ExtranetApi')},
        @{selected=@('ExtranetWeb','ExtranetApi','PublicApi'); builds=@('ExtranetApi-restore','ExtranetApi-build','ui-build','PublicApi-restore','PublicApi-build'); hosts=@('ExtranetApi','UI','PublicApi'); fields=@('api','ui','publicApi'); viaNginx=@('UI','ExtranetApi','PublicApi','PublicApi')}
    )) {
        if ($case.selected -contains 'ExtranetWeb') { $null = [IO.Directory]::CreateDirectory((Join-Path $worktree 'src/ExtranetWeb/node_modules')) }
        $plan = & $resolve -Components $case.selected
        $script:childCalls = @(); $script:probes = @(); $script:buildCalls = @(); $script:listeners=@(); $script:stateSaves=0
        $script:state = [pscustomobject]@{api=$null;ui=$null;internalApi=$null;publicApi=$null;baseUrl='http://travelline:12345'}
        & $buildSelection
        Start-SelectedHosts
        Test-SelectedHosts
        $label = $case.selected -join '+'
        Same $script:buildCalls $case.builds "$label builds"
        Same $script:childCalls $case.hosts "$label starts"
        Same @('api','ui','internalApi','publicApi' | Where-Object { $null -ne $script:state.$_ }) $case.fields "$label manifest hosts"
        Same $script:stateSaves $case.hosts.Count "$label per-host registration"
        $expectedListeners = @(for ($i=0; $i -lt $case.hosts.Count; $i++) {
            $hostName=$case.hosts[$i]
            $exe=if ($hostName -eq 'UI') { 'node.exe' } else { "$hostName.exe" }
            "$($i+1)/$exe/$hostName-host"
        })
        Same $script:listeners $expectedListeners "$label listener ownership"
        Same @($script:probes | Where-Object { $_ -match '/False/http://127\.0\.0\.1:\d+/health/readiness$' } | ForEach-Object { $_.Split('/')[0] }) @($case.hosts | Where-Object { $_ -ne 'UI' }) "$label direct probes"
        Same @($script:probes | Where-Object { $_ -like '*/True/http://travelline:12345/*' } | ForEach-Object { $_.Split('/')[0] }) $case.viaNginx "$label proxy probes"
        Same $script:probes.Count (@($case.hosts | Where-Object { $_ -ne 'UI' }).Count+$case.viaNginx.Count) "$label total probes"
        Write-Host "PASS: $label builds, starts and probes only selected hosts."
    }

    $configPath = Join-Path $runDirectory 'nginx.conf'
    foreach ($mask in 0..3) {
        $ports = @{}
        if ($mask -band 1) { $ports.InternalApiPort = 59003 }
        if ($mask -band 2) { $ports.PublicApiPort = 59004 }
        & $writeNginx -UiPort 59001 -ExtranetApiPort 59002 @ports -RunId 'abcdef123456' -OutFile $configPath
        $config = [IO.File]::ReadAllText($configPath)
        Same ([regex]::Matches($config,'return 503;').Count) ((1-[bool]($mask -band 1))+2*(1-[bool]($mask -band 2))) 'unavailable routes'
        Same ([regex]::Matches($config,'proxy_pass http://host\.docker\.internal:59003;').Count) ([int][bool]($mask -band 1)) 'InternalApi route'
        Same ([regex]::Matches($config,'proxy_pass http://host\.docker\.internal:59004;').Count) (2*[int][bool]($mask -band 2)) 'PublicApi routes'
        Same ([regex]::Matches($config,'rewrite \(\?i\)\^/sm/be').Count) ([int][bool]($mask -band 2)) 'PublicApi alias rewrites only to active upstream'
        if ($config -match '__SM_' -or $config -notmatch 'host\.docker\.internal:59001;' -or $config -notmatch 'host\.docker\.internal:59002;') { throw 'Incomplete UI/API proxy configuration.' }
    }
    Write-Host 'PASS: generated nginx locations for absent InternalApi/PublicApi return 503; selected ports are preserved.'
} finally {
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $true) }
}
