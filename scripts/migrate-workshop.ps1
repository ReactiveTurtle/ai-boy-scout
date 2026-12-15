# One-time retirement of the optional workshop implementation after the native workshop was published.
# Called only by the standard updater while stopped, with both update/build locks held. Never deletes history.
param([Parameter(Mandatory = $true)][string]$RepositoryRoot)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_UPDATE_SESSION -or -not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the standard TodoGraph updater.' }
$source = Join-Path $RepositoryRoot 'artifacts/todo-graph/plugins/plugin-workshop'
if (-not (Test-Path -LiteralPath $source)) { return }
. (Join-Path $PSScriptRoot 'todograph-plugin-installation.ps1')
Assert-TodoGraphPlainPluginPath $source
$files = @(Get-TodoGraphPluginFiles $source)
$manifest = [IO.File]::ReadAllText((Join-Path $source 'plugin.json')) | ConvertFrom-Json
if ($manifest.id -cne 'plugin-workshop' -or $manifest.assembly -cne 'PluginWorkshop.Plugin.dll') { throw 'Workshop package identity is not confirmed; it was left untouched.' }
$backup = Join-Path $RepositoryRoot ('artifacts/workshop-migration/' + [Guid]::NewGuid().ToString('N') + '/plugin-workshop')
Assert-TodoGraphPlainPluginPath $backup
$hash = Get-TodoGraphPluginHash $source $files
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($backup)) | Out-Null
[IO.Directory]::Move($source, $backup)
Write-Host "Retired optional workshop package to '$backup'; SHA256=$hash. Git-common-directory chat history and host assignments remain in place for the native workshop."
