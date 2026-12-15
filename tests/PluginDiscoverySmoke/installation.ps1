$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$valid = '{"id":"owned-proof","api":{"contractVersion":"1.0","description":"Owned API","operations":[{"id":"comments.list","description":"Read owned comments","method":"GET","path":"/projects/{projectId}/comments","context":"project","readOnly":true,"parameters":[{"name":"projectId","location":"path","required":true,"schema":{"type":"string"}},{"name":"directory","location":"query","required":true,"schema":{"type":"string"}}],"responseSchema":{"type":"object","properties":{"items":{"type":"array","items":{"type":"string"}}},"required":["items"],"additionalProperties":false},"permissions":[]}]}}'
Assert-TodoGraphPluginPublicApi $valid ($valid | ConvertFrom-Json)
$implicit = $valid.Replace('{"name":"projectId","location":"path","required":true,"schema":{"type":"string"}},', '')
Assert-TodoGraphPluginPublicApi $implicit ($implicit | ConvertFrom-Json)
foreach ($invalid in @(
    $valid.Replace('"api":{', '"api":null,"other":{'),
    $valid.Replace('"contractVersion":"1.0"', '"contractVersion":"1.0","contractVersion":"1.0"'),
    $valid.Replace('"contractVersion":"1.0"', '"contractVersion":"1.0","unknown":true'),
    $valid.Replace('"location":"query"', '"location":"header"'),
    $valid.Replace('/projects/{projectId}/comments', 'https://foreign.invalid/comments'),
    $valid.Replace('/projects/{projectId}/comments', '/projects/{projectId}/../comments'),
    $valid.Replace('"schema":{"type":"string"}', '"schema":{"type":"object"}'),
    $valid.Replace('"permissions":[]', '"permissions":null')
)) {
    $refused = $false
    try { Assert-TodoGraphPluginPublicApi $invalid ($invalid | ConvertFrom-Json) } catch { $refused = $true }
    if (-not $refused) { throw "Installer accepted malformed API: $invalid" }
}
Write-Host 'PASS installation API metadata: bounded shape/schema, duplicate keys, null/unknown/header/URL/traversal refusal; no package code executed.'
$command = '{"api":{"contractVersion":"1.0","description":"Owned command","operations":[{"id":"command.run","description":"Bounded project command","method":"POST","path":"/projects/{projectId}/commands","context":"project","readOnly":false,"parameters":[],"requestSchema":{"type":"object","properties":{"requestId":{"type":"string","format":"uuid"}},"required":["requestId"]},"responseSchema":{"type":"object"},"permissions":[]}]}}'
Assert-TodoGraphPluginPublicApi $command ($command | ConvertFrom-Json)
foreach ($invalid in @(
    $command.Replace('"method":"POST"', '"method":"PUT"'),
    $command.Replace('"readOnly":false', '"readOnly":true'),
    $command.Replace('"context":"project"', '"context":"global"').Replace('/projects/{projectId}/commands', '/commands'),
    $command.Replace('"required":["requestId"]', '"required":[]'),
    $command.Replace('"format":"uuid"', '"format":"text"'),
    $command.Replace('"requestSchema":{"type":"object","properties":{"requestId":{"type":"string","format":"uuid"}},"required":["requestId"]}', '"requestSchema":null'),
    $command.Replace('"requestSchema":{', '"requestSchema":{"unknown":true,')
)) {
    $refused = $false
    try { Assert-TodoGraphPluginPublicApi $invalid ($invalid | ConvertFrom-Json) } catch { $refused = $true }
    if (-not $refused) { throw "Installer accepted malformed command schema: $invalid" }
}
Write-Host 'PASS installation command schema: explicit project POST, readOnly=false and required UUID requestId; no execution or permission grant.'
$contribution = '{"contributions":[{"slot":"worktree.tab","entry":"main.js","element":"owned-tab","title":"Owned tab","order":10,"aliases":["comments"]}]}'
Assert-TodoGraphPluginContributions ($contribution | ConvertFrom-Json)
foreach ($invalid in @(
    $contribution.Replace('["comments"]', 'null'),
    $contribution.Replace('["comments"]', '["work"]'),
    $contribution.Replace('["comments"]', '["changes"]'),
    $contribution.Replace('["comments"]', '["plugin:other"]'),
    $contribution.Replace('["comments"]', '["comments","comments"]'),
    $contribution.Replace('"worktree.tab"', '"project.tab"'),
    $contribution.Replace('"aliases"', '"Aliases"'),
    $contribution.Replace('"aliases"', '"unknown"')
)) {
    $refused = $false
    try { Assert-TodoGraphPluginContributions ($invalid | ConvertFrom-Json) } catch { $refused = $true }
    if (-not $refused) { throw "Installer accepted malformed contribution: $invalid" }
}
$classifierRoot = Join-Path (Get-Location) ('artifacts/plugin-discovery-classifier/' + [Guid]::NewGuid().ToString('N'))
$previous = Join-Path $classifierRoot 'previous'; $next = Join-Path $classifierRoot 'next'
New-Item -ItemType Directory -Path $previous, $next -Force | Out-Null
$manifest = $contribution | ConvertFrom-Json
$manifest | Add-Member -NotePropertyName runtimeMode -NotePropertyValue 'isolated-v1'
$manifest | Add-Member -NotePropertyName id -NotePropertyValue 'owned-proof'
$manifest | Add-Member -NotePropertyName apiVersion -NotePropertyValue 1
$manifest | Add-Member -NotePropertyName assembly -NotePropertyValue 'owned.dll'
[IO.File]::WriteAllText((Join-Path $previous 'plugin.json'), ($manifest | ConvertTo-Json -Depth 10))
[IO.File]::WriteAllText((Join-Path $next 'plugin.json'), ($manifest | ConvertTo-Json -Depth 10))
$scoped = $false
try { Assert-TodoGraphUpdateRequiresHost $previous $next } catch { if ($_.Exception.Message -notmatch 'Compatible isolated backend update requires') { throw }; $scoped = $true }
if (-not $scoped) { throw 'Identical alias contents were incorrectly classified as a root-contract change.' }
$manifest.contributions[0].aliases = @('changed-alias')
[IO.File]::WriteAllText((Join-Path $next 'plugin.json'), ($manifest | ConvertTo-Json -Depth 10))
Assert-TodoGraphUpdateRequiresHost $previous $next
Write-Host 'PASS contribution aliases: omitted legacy fields preserved, syntax/reserved/duplicate/slot validation and scoped-vs-host content classifier.'
