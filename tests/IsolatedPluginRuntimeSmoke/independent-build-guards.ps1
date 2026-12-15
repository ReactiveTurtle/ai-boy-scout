$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/independent-plugin-build-guards/' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$publisher = Join-Path (Get-Location) 'scripts/publish-plugins.ps1'
$checks = [Collections.Generic.List[string]]::new()
function node { throw 'Unexpected UI build after failed preflight.' }
function dotnet { throw 'Unexpected DLL build after failed preflight.' }
function Refuses([string]$Label, [scriptblock]$Action, [string]$Expected) {
    try { & $Action } catch {
        if ($_.Exception.Message -notmatch $Expected) { throw "Wrong refusal for ${Label}: $($_.Exception.Message)" }
        $checks.Add($Label); return
    }
    throw "Accepted unsafe independent build: $Label"
}
$installed = Join-Path (Get-Location) 'artifacts/todo-graph/plugins'
Refuses 'installed catalog forbidden' { & $publisher -PluginId git-changes -Output $installed } 'must not target the installed'
Refuses 'installed descendant forbidden' { & $publisher -PluginId git-changes -Output (Join-Path $installed 'nested') } 'must not target the installed'
Refuses 'unknown source ID' { & $publisher -PluginId unregistered-proof -Output $root } 'exactly one existing'
Refuses 'malformed source ID' { & $publisher -PluginId '../git-changes' -Output $root } 'PluginId'
[IO.Directory]::CreateDirectory((Join-Path $root 'git-changes')) | Out-Null
$sentinel = Join-Path $root 'git-changes/user.pending.dll'
[IO.File]::WriteAllText($sentinel, 'User data extension does not grant permission to overwrite.')
Refuses 'stale output preserves every file' { & $publisher -PluginId git-changes -Output $root } 'output must be absent'
if ([IO.File]::ReadAllText($sentinel) -ne 'User data extension does not grant permission to overwrite.') { throw 'Build guard modified an existing file.' }
$target = Join-Path $root 'plain'; [IO.Directory]::CreateDirectory($target) | Out-Null
$link = Join-Path $root 'junction'; New-Item -ItemType Junction -Path $link -Target $target | Out-Null
Refuses 'reparse output forbidden' { & $publisher -PluginId git-changes -Output $link } 'Reparse points'
[IO.File]::WriteAllText((Join-Path $root 'result.json'), (@{ passed=$true; checks=@($checks); buildCommandsExecuted=$false; installedFilesChanged=$false } | ConvertTo-Json -Depth 5))
Write-Output "PASS independent package build preflight guards, no build/execution or installed changes: $root"
