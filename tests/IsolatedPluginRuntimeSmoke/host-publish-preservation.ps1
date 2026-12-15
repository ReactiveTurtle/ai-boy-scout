$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/host-publish-preservation/' + [Guid]::NewGuid().ToString('N'))
$hostOutput = Join-Path $root 'artifacts/todo-graph'
$plugin = Join-Path $hostOutput 'plugins/existing-proof'
[IO.Directory]::CreateDirectory((Join-Path $plugin 'state/empty')) | Out-Null
foreach ($file in @('plugin.json','private.dll','ui/main.js','.todograph-installation.json','disabled','state/user.db')) {
    $path=Join-Path $plugin $file; [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    [IO.File]::WriteAllText($path, "Preserve exact existing content: $file")
}
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$before=Get-TodoGraphPluginHash $plugin @(Get-TodoGraphPluginFiles $plugin)
dotnet publish src/AppHost/AppHost.csproj -c Release -o $hostOutput
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($before -cne (Get-TodoGraphPluginHash $plugin @(Get-TodoGraphPluginFiles $plugin))) { throw 'Host dotnet publish changed existing plugin files.' }
$source=Join-Path $root 'src/TodoGraph.Api/wwwroot'; $target=Join-Path $hostOutput 'wwwroot'
[IO.Directory]::CreateDirectory($source) | Out-Null
[IO.Directory]::CreateDirectory($target) | Out-Null
[IO.File]::WriteAllText((Join-Path $source 'index.html'), '<html>new owned fixture host UI</html>')
[IO.File]::WriteAllText((Join-Path $source 'main-proof.js'), '// new host UI')
[IO.File]::WriteAllText((Join-Path $target 'index.html'), '<html>old owned fixture host UI</html>')
[IO.File]::WriteAllText((Join-Path $target 'old-proof.js'), '// retain old hashed asset for open tabs')
$scripts=Join-Path $root 'scripts'; [IO.Directory]::CreateDirectory($scripts) | Out-Null
[IO.File]::Copy((Join-Path (Get-Location) 'scripts/deploy-todograph-static-ui.mjs'), (Join-Path $scripts 'deploy-todograph-static-ui.mjs'))
$prior=$env:BOY_SCOUT_UPDATE_SESSION
try {
    $env:BOY_SCOUT_UPDATE_SESSION=$env:BOY_SCOUT_VERIFY_SESSION # Owned static fixture only, not production.
    node (Join-Path $scripts 'deploy-todograph-static-ui.mjs')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally { $env:BOY_SCOUT_UPDATE_SESSION=$prior }
if ($before -cne (Get-TodoGraphPluginHash $plugin @(Get-TodoGraphPluginFiles $plugin))) { throw 'Host static publication changed plugin files.' }
if (-not [IO.File]::Exists((Join-Path $target 'old-proof.js')) -or [IO.File]::ReadAllText((Join-Path $target 'index.html')) -cne '<html>new owned fixture host UI</html>') { throw 'Host index/new asset/old asset preservation failed.' }
$package=[IO.File]::ReadAllText((Join-Path (Get-Location) 'package.json')) | ConvertFrom-Json
if ($package.scripts.'publish:todo-graph' -match 'publish-plugins|build-plugin-ui') { throw 'Full host publish still builds/publishes plugins.' }
if (-not [IO.Directory]::Exists((Join-Path $plugin 'state/empty'))) { throw 'Empty plugin data directory lost.' }
[IO.File]::WriteAllText((Join-Path $root 'result.json'), (@{ passed=$true; realHostPublish=$true; hostStaticPublish=$true; pluginHashBefore=$before; pluginHashAfter=$before; emptyDataPreserved=$true; productionUnchanged=$true } | ConvertTo-Json -Depth 5))
Write-Output "PASS actual host publish and static deployment preserve all existing plugin code/UI/metadata/disabled/data: $root"
