$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$root = Join-Path $repository ('artifacts/host-update-availability/' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$source = [IO.File]::ReadAllText((Join-Path $repository 'scripts/install-todograph-autostart.ps1'))
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
$prepareStart = $source.IndexOf('$hostStage =')
$prepareEnd = $source.IndexOf('$powerShell =', $prepareStart)
$prepare = [scriptblock]::Create($source.Substring($prepareStart, $prepareEnd - $prepareStart))
$publication = @($ast.EndBlock.Statements | Where-Object {
    $_ -is [Management.Automation.Language.TryStatementAst] -and $_.Body.Extent.Text.Contains('$stopAttempted = $true')
})
if ($publication.Count -ne 1) { throw 'Expected one actual updater stop/publication/recovery block.' }
if ($prepareEnd -gt $publication[0].Extent.StartOffset) { throw 'Preparation must precede the stop block.' }
if ($publication[0].Body.Extent.Text -match '\brun publish:|\bdotnet(\.exe)?\s+(build|publish)|run build:') { throw 'Compilation after stop is forbidden.' }
$prepareScript = Join-Path $repository 'scripts/prepare-todograph-host.ps1'
$results = [Collections.Generic.List[object]]::new()

function Check([bool]$Value, [string]$Message) {
    if (-not $Value) { throw $Message }
    Write-Host "PASS $Message"
}
function Run-OwnedCase([string]$Mode) {
    $repositoryRoot = Join-Path $root $Mode
    $ownedInstalled = Join-Path $repositoryRoot 'artifacts/todo-graph'
    $plugin = Join-Path $ownedInstalled 'plugins/owned-neighbor'
    [IO.Directory]::CreateDirectory($plugin) | Out-Null
    [IO.File]::WriteAllText((Join-Path $ownedInstalled 'TodoGraph.Api.dll'), 'old-host')
    [IO.File]::WriteAllText((Join-Path $plugin 'state.db'), 'preserve-neighbor-data')
    $running = Join-Path $repositoryRoot 'running'
    [IO.File]::WriteAllText($running, 'old-host')
    $events = [Collections.Generic.List[string]]::new()
    $ownedScripts = Join-Path $repositoryRoot 'scripts'
    [IO.Directory]::CreateDirectory($ownedScripts) | Out-Null
    [IO.File]::WriteAllText((Join-Path $ownedScripts 'migrate-workshop.ps1'), '# Owned no-op: never migrate production.')
    $removeScript = Join-Path $ownedScripts 'remove.ps1'
    [IO.File]::WriteAllText($removeScript, @'
param([switch]$PreserveOpenCodeServer, [string]$SessionId)
if (-not $events.Contains('prepared')) { throw 'Stop before completed preparation.' }
$events.Add('stop')
Remove-Item -LiteralPath $running -ErrorAction Stop
'@)
    # Native build commands are fixture fakes; the production prepare script and
    # installer preparation/copy/recovery blocks execute unchanged control flow.
    function npm.cmd {
        $events.Add('ui-build')
        Check (Test-Path -LiteralPath $running) "$Mode UI build leaves installed app running"
        Check ([IO.File]::ReadAllText((Join-Path $ownedInstalled 'TodoGraph.Api.dll')) -ceq 'old-host') "$Mode build does not overwrite installed DLL"
        $global:LASTEXITCODE = if ($Mode -eq 'ui-failure') { 17 } else { 0 }
    }
    function dotnet.exe {
        $events.Add('host-build')
        Check (Test-Path -LiteralPath $running) "$Mode host publish leaves installed app running"
        $global:LASTEXITCODE = if ($Mode -eq 'host-failure') { 18 } else { 0 }
        if ($global:LASTEXITCODE -ne 0) { return }
        $output = $args[([Array]::IndexOf($args, '--output') + 1)]
        [IO.Directory]::CreateDirectory((Join-Path $output 'wwwroot')) | Out-Null
        foreach ($file in @('TodoGraph.Api.dll', 'TodoGraph.Api.deps.json', 'TodoGraph.Api.runtimeconfig.json', 'wwwroot/index.html')) {
            if ($Mode -eq 'incomplete' -and $file -eq 'wwwroot/index.html') { continue }
            [IO.File]::WriteAllText((Join-Path $output $file), 'new-host')
        }
        if ($Mode -eq 'plugin-in-host') { [IO.Directory]::CreateDirectory((Join-Path $output 'plugins')) | Out-Null }
    }
    function Get-Command {
        param([string]$Name, [string]$ErrorAction)
        if ($Name -ne 'npm.cmd') { throw "Unexpected command lookup: $Name" }
        return [PSCustomObject]@{ Source = {
            $arguments = @($args)
            $outputIndex = [Array]::IndexOf($arguments, '-Output')
            if ($arguments[1] -ne 'publish:todo-graph' -or $outputIndex -lt 0) { throw ('Unexpected prepare invocation: ' + ($arguments -join '|')) }
            $Output = $arguments[$outputIndex + 1]
            & $prepareScript -Output $Output
            $events.Add('prepared')
            $global:LASTEXITCODE = 0
        } }
    }
    $SessionId = $env:BOY_SCOUT_VERIFY_SESSION
    $preparedPlugin = $null; $UpdatePlugin = $false; $RecoverPluginUpdate = $null; $ImportLegacyData = $null
    $applicationStopped = $false; $stopAttempted = $false; $packageApplied = $false
    $startApplication = {
        $events.Add('start')
        Check ([IO.File]::ReadAllText((Join-Path $ownedInstalled 'TodoGraph.Api.dll')) -ceq 'new-host') 'Ready host is installed before start'
        [IO.File]::WriteAllText($running, 'new-host')
    }
    $waitApplication = {
        $events.Add('ready')
        Check ((Test-Path -LiteralPath $running) -and (Test-Path -LiteralPath (Join-Path $ownedInstalled 'wwwroot/index.html'))) 'Readiness follows publication/start'
    }
    # Only fixture transport/root paths are substituted: the production app/port
    # must never be stopped, bound or copied by this test.
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
    $publish = [scriptblock]::Create($publication[0].Extent.Text.Replace('5207', [string]$port).Replace('$PSScriptRoot', '$ownedScripts'))
    $failure = $null
    try { . $prepare; . $publish } catch { $failure = $_.Exception.Message }
    if ($Mode -eq 'success') {
        Check (-not $failure) "Successful fixture update: $failure"
        Check (($events -join ',') -ceq 'ui-build,host-build,prepared,stop,start,ready') 'Build/preparation precede stop; no build occurs while offline'
        Check ([IO.File]::ReadAllText($running) -ceq 'new-host') 'Successful fixture runs new host'
    } else {
        Check ([bool]$failure) "$Mode propagates preparation failure"
        $expectedEvents = if ($Mode -eq 'ui-failure') { 'ui-build' } else { 'ui-build,host-build' }
        Check (($events -join ',') -ceq $expectedEvents) "$Mode reaches the intended failing preparation stage: $failure"
        $expectedFailure = switch ($Mode) {
            'ui-failure' { 'TodoGraph UI build failed' }
            'host-failure' { 'TodoGraph host publish failed' }
            'incomplete' { 'Prepared host file is missing' }
            'plugin-in-host' { 'Host preparation must not contain plugin packages' }
        }
        Check ($failure.Contains($expectedFailure)) "$Mode fails for the expected reason"
        Check (-not $stopAttempted -and -not $events.Contains('stop')) "$Mode never attempts stop"
        Check ([IO.File]::ReadAllText($running) -ceq 'old-host') "$Mode leaves old host running"
        Check ([IO.File]::ReadAllText((Join-Path $ownedInstalled 'TodoGraph.Api.dll')) -ceq 'old-host') "$Mode leaves installed host unchanged"
    }
    Check ([IO.File]::ReadAllText((Join-Path $plugin 'state.db')) -ceq 'preserve-neighbor-data') "$Mode preserves neighboring plugin"
    $results.Add(@{ mode = $Mode; events = @($events); failure = $failure; passed = $true })
}
foreach ($mode in @('ui-failure', 'host-failure', 'incomplete', 'plugin-in-host', 'success')) { Run-OwnedCase $mode }

# Real prepare entrypoint refuses dangerous/stale output before any native build.
$production = Join-Path $repository 'artifacts/todo-graph'
foreach ($output in @($production, (Join-Path $production 'nested-output'), (Split-Path -Parent $production), $root)) {
    $rejected = $false
    try { & $prepareScript -Output $output } catch { $rejected = $true }
    Check $rejected "Preparation rejects installed/ancestor/existing output: $output"
}
$global:LASTEXITCODE = 0
[IO.File]::WriteAllText((Join-Path $root 'result.json'), (@{ passed = $true; cases = @($results); nativeBuildsFaked = $true; productionUntouched = $true } | ConvertTo-Json -Depth 8))
Write-Host "Evidence: $root"
