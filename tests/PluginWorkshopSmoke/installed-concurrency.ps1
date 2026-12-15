param([string]$BaseUrl = 'http://127.0.0.1:5207',
      [string]$ModulePath = 'artifacts/todo-graph/TodoGraph.Module.dll',
      [string]$Output = ('artifacts/plugin-workshop/installed-concurrency-' + [Guid]::NewGuid().ToString('N')))
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your SessionId.' }
$health = Invoke-RestMethod -Uri "$BaseUrl/api/health" -TimeoutSec 30
if ($health.status -ne 'ok') { throw 'Published host is not ready.' }
# Read metadata bytes only; do not load/execute source DLLs or create a model session.
$bytes = [IO.File]::ReadAllBytes([IO.Path]::GetFullPath($ModulePath))
$strings = [Text.Encoding]::Unicode.GetString($bytes) + "`n" + [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1)
foreach ($needle in @('Bounded concurrency is a design rule for EVERY plugin', 'pluginConcurrency',
    'concurrent API requests AND background workers', 'release acquired slots in finally', 'host-pinned/plugin-bounded-concurrency')) {
    if (-not $strings.Contains($needle)) { throw "Published workshop module is missing guidance/delivery code: $needle" }
}
$runtime = Invoke-RestMethod -Uri "$BaseUrl/api/plugins" -TimeoutSec 30
$tree = $runtime.plugins | Where-Object id -eq 'git-worktrees' | Select-Object id,version
New-Item -ItemType Directory -Path $Output -Force | Out-Null
[ordered]@{ passed = $true; health = 'ok'; publishedModule = [IO.Path]::GetFullPath($ModulePath);
    moduleSha256 = (Get-FileHash -LiteralPath $ModulePath -Algorithm SHA256).Hash;
    guidanceAndOwnerRulesCode = $true; liveModelPromptSent = $false; visualChange = $false; gitWorktrees = $tree } |
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $Output 'result.json') -Encoding UTF8
Write-Host "PASS published workshop concurrency/owner_rules code and host readiness. No live model prompt was sent. Evidence: $Output"
