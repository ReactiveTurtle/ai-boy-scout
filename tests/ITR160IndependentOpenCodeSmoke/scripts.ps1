param([Parameter(Mandatory = $true)][string]$Repository)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through invoke-verify.' }
foreach ($relative in @('scripts/todograph-opencode.ps1', 'scripts/run-todograph-opencode-background.ps1',
    'scripts/install-todograph-autostart.ps1', 'scripts/remove-todograph-autostart.ps1', 'scripts/run-todograph-api-background.ps1')) {
    $tokens = $null; $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $Repository $relative), [ref]$tokens, [ref]$errors) | Out-Null
    if ($errors.Count) { throw ($errors | Out-String) }
}
$previous = $env:LOCALAPPDATA
$root = Join-Path $Repository "artifacts\itr160-ownership-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path (Join-Path $root 'todo-graph-v2') -Force | Out-Null
try {
    $env:LOCALAPPDATA = $root
    . (Join-Path $Repository 'scripts\todograph-opencode.ps1')
    $script:process = [pscustomobject]@{ Name = 'opencode.exe'; ProcessId = 12345; CreationDate = [DateTime]::UtcNow;
        CommandLine = '"C:\installed\opencode.exe" serve --hostname 127.0.0.1 --port 4096' }
    $script:listening = $true
    $script:task = [pscustomobject]@{ Actions = [pscustomobject]@{ Arguments = "-File `"$(Join-Path $Repository 'scripts\run-todograph-opencode-background.ps1')`"" } }
    function Get-NetTCPConnection { param($State, $LocalPort, $ErrorAction) if ($script:listening) { [pscustomobject]@{ OwningProcess = 12345 } } }
    function Get-CimInstance { param($ClassName, $Filter) $script:process }
    function Get-ScheduledTask { param($TaskName, $ErrorAction) $script:task }
    $record = @{ repositoryRoot = $Repository; processId = 12345; creationTime = $script:process.CreationDate.ToUniversalTime().ToString('o') }
    $identity = Join-Path $root 'todo-graph-v2\opencode-server.json'
    $record | ConvertTo-Json | Set-Content -LiteralPath $identity -Encoding UTF8
    if ((Get-TodoGraphManagedOpenCodeProcess -RepositoryRoot $Repository).ProcessId -ne 12345) { throw 'Valid independent identity was rejected.' }
    function MustReject([scriptblock]$Action) {
        try { & $Action; throw 'Ownership check unexpectedly succeeded.' }
        catch { if ($_.Exception.Message -notlike '*left untouched*') { throw } }
    }
    $record.processId = 54321; $record | ConvertTo-Json | Set-Content -LiteralPath $identity -Encoding UTF8
    MustReject { Get-TodoGraphManagedOpenCodeProcess -RepositoryRoot $Repository }
    $record.processId = 12345; $record.creationTime = [DateTime]::UtcNow.AddDays(-1).ToString('o')
    $record | ConvertTo-Json | Set-Content -LiteralPath $identity -Encoding UTF8
    MustReject { Get-TodoGraphManagedOpenCodeProcess -RepositoryRoot $Repository }
    $script:process.Name = 'unrelated.exe'
    MustReject { Get-TodoGraphOpenCodeProcess }
    $script:process.Name = 'opencode.exe'; $script:process.CommandLine = 'opencode serve --hostname 0.0.0.0 --port 4096'
    MustReject { Get-TodoGraphOpenCodeProcess }
    $script:task.Actions.Arguments = '-File "C:\other-installation\run-todograph-opencode-background.ps1"'
    MustReject { Get-TodoGraphManagedOpenCodeProcess -RepositoryRoot $Repository }
    $script:task = $null
    if ($null -ne (Get-TodoGraphManagedOpenCodeProcess -RepositoryRoot $Repository)) { throw 'An unregistered external server was adopted for removal.' }
    $script:listening = $false
    if ($null -ne (Get-TodoGraphOpenCodeProcess)) { throw 'Missing listener was treated as running.' }
    'PASS: PowerShell parse and managed-server identity checks: PID reuse, stale creation time, foreign executable/host/task and unregistered servers remain untouched.'
} finally {
    $env:LOCALAPPDATA = $previous
    Remove-Item -LiteralPath $root -Recurse -Force
}
