param(
    [Parameter(Mandatory=$true)][ValidateSet('Capture','Check')][string]$Action,
    [string]$Output = 'artifacts/scoped-gitlab-production-82a4d1f6'
)
$ErrorActionPreference='Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1 for this GET/hash-only check, not for the actual scoped Update.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$directory=[IO.Path]::GetFullPath($Output)
$base='http://127.0.0.1:5207'
function Json([string]$Path) {
    $response=Invoke-WebRequest -Uri ($base + $Path) -UseBasicParsing -TimeoutSec 15
    if ($response.StatusCode -ne 200 -or $response.Headers['Content-Type'] -notmatch '^application/json') { throw "Expected native JSON, not an HTML fallback: $Path" }
    return $response.Content | ConvertFrom-Json
}
function Snapshot {
    $catalog=Json '/api/plugins'
    if (@($catalog.errors).Count) { throw 'Plugin catalog has errors.' }
    $listener=@(Get-NetTCPConnection -LocalPort 5207 -State Listen -ErrorAction Stop | Select-Object -ExpandProperty OwningProcess -Unique)
    if ($listener.Count -ne 1) { throw 'Expected one identified host listener.' }
    $process=Get-Process -Id $listener[0] -ErrorAction Stop
    $packages=[ordered]@{}
    foreach ($plugin in $catalog.plugins) {
        $path=Join-Path (Get-Location) ('artifacts/todo-graph/plugins/' + $plugin.id)
        $packages[$plugin.id]=Get-TodoGraphPluginHash $path @(Get-TodoGraphPluginFiles $path)
    }
    $settings=@(foreach ($project in (Json '/api/projects')) {
        if (-not $project.id) { throw 'Project list item has no identity.' }
        $view=Json ('/api/plugins/projects/' + $project.id)
        if ($view.projectId -ne $project.id -or $null -eq $view.plugins) { throw 'Project plugin preference projection has the wrong shape.' }
        $view
    })
    return [ordered]@{ hostPid=$process.Id; hostStartedTicks=$process.StartTime.ToUniversalTime().Ticks;
        hostSha256=(Get-FileHash 'artifacts/todo-graph/TodoGraph.Plugins.Host.dll').Hash;
        moduleSha256=(Get-FileHash 'artifacts/todo-graph/TodoGraph.Module.dll').Hash;
        catalog=$catalog; packages=$packages; projectSettings=$settings;
        providerSelection=(Json '/api/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/application-launch-provider') }
}
if ($Action -eq 'Capture') {
    if (Test-Path -LiteralPath $directory) { throw 'Capture directory already exists; do not overwrite a prior before snapshot.' }
    $snapshot=Snapshot
    if (@($snapshot.catalog.plugins | Where-Object { $_.id -eq 'gitlab-comments' -and $_.version -eq '1.10.2' -and $_.runtimeMode -eq 'isolated-v1' }).Count -ne 1) { throw 'Expected original registered GitLab1.10.2 before its scoped update.' }
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    [IO.File]::WriteAllText((Join-Path $directory 'before.json'), ($snapshot | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Write-Output "Captured GET-only host identity, package hashes and project preferences: $directory"
    return
}
$before=[IO.File]::ReadAllText((Join-Path $directory 'before.json')) | ConvertFrom-Json
$after=Snapshot
[IO.File]::WriteAllText((Join-Path $directory 'after.json'), ($after | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
if ($after.hostPid -ne $before.hostPid -or $after.hostStartedTicks -ne $before.hostStartedTicks -or $after.hostSha256 -cne $before.hostSha256 -or $after.moduleSha256 -cne $before.moduleSha256) { throw 'Host identity/code changed across the scoped update; no no-restart proof is claimed.' }
$original=@($before.catalog.plugins | ForEach-Object { $_.id } | Sort-Object)
$current=@($after.catalog.plugins | ForEach-Object { $_.id } | Sort-Object)
if (Compare-Object $original $current) { throw 'Installed plugin identities changed.' }
foreach ($id in $current | Where-Object { $_ -ne 'gitlab-comments' }) {
    if ($before.packages.$id -cne $after.packages[$id]) { throw "Unrelated package changed: $id" }
}
if (@($after.catalog.plugins | Where-Object { $_.id -eq 'gitlab-comments' -and $_.version -eq '1.10.3' -and $_.runtimeMode -eq 'isolated-v1' }).Count -ne 1) { throw 'GitLab1.10.3 not confirmed loaded.' }
$candidate=[IO.Path]::GetFullPath('artifacts/gitlab-isolated-followup-82a4d1f6/gitlab-comments')
foreach ($file in Get-TodoGraphPluginFiles $candidate) {
    $relative=$file.Substring($candidate.Length + 1)
    $actual=Join-Path (Get-Location) ('artifacts/todo-graph/plugins/gitlab-comments/' + $relative)
    if ((Get-FileHash -LiteralPath $actual).Hash -cne (Get-FileHash -LiteralPath $file).Hash) { throw "Scoped installed managed file differs from verified candidate: $relative" }
}
foreach ($project in $before.projectSettings) { foreach ($plugin in $project.plugins) { if ($plugin.id -eq 'gitlab-comments') { $plugin.version='1.10.3' } } }
if (@($before.projectSettings | Where-Object { -not $_.projectId -or $null -eq $_.plugins }).Count) { throw 'Original capture has no valid project preferences (fixture bug). Do not reconstruct a pre-update baseline after the operation.' }
if (($before.projectSettings | ConvertTo-Json -Depth 10 -Compress) -cne ($after.projectSettings | ConvertTo-Json -Depth 10 -Compress)) { throw 'Project preferences/scope/availability changed beyond the expected GitLab version.' }
if (($before.providerSelection | ConvertTo-Json -Depth 8 -Compress) -cne ($after.providerSelection | ConvertTo-Json -Depth 8 -Compress)) { throw 'Project launch binding changed.' }
[IO.File]::WriteAllText((Join-Path $directory 'result.json'), (@{ passed=$true; installed=$true; sameHostProcess=$true; allOtherPackageHashesPreserved=$true;
    projectPreferencesAndLaunchBindingPreserved=$true; actualVersion='1.10.3'; noUserGitLabOrModelWrites=$true } | ConvertTo-Json -Depth 5))
Write-Output "PASS production GitLab scoped update1.10.2->1.10.3, same host process, all other package hashes/preferences/launch binding preserved: $directory"
