$ErrorActionPreference = 'Stop'
# This bootstrap must never install or execute downloaded tools on the host.
if ($env:USERNAME -ne 'WDAGUtilityAccount' -or !(Test-Path -LiteralPath 'C:/WorkshopToolchain/windows-toolchain.lock.json')) {
    throw 'Guest-only Windows toolchain bootstrap: WDAGUtilityAccount and read-only kit mapping are required.'
}
$manifest = Get-Content -LiteralPath 'C:/WorkshopToolchain/windows-toolchain.lock.json' -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1 -or $manifest.architecture -ne 'win-x64' -or $manifest.packages.Count -ne 3) { throw 'Invalid reviewed toolchain kit.' }
$tools = 'C:/WorkshopTools'
if (Test-Path -LiteralPath $tools) { throw 'Owned tool directory already exists; do not silently repeat extraction or an uncertain bootstrap.' }
foreach ($package in $manifest.packages) {
    if ($package.id -notin @('dotnet','node','git') -or $package.fileName -cnotmatch '^[A-Za-z0-9._-]+$' -or $package.hashAlgorithm -notin @('SHA256','SHA512')) { throw 'Invalid guest kit declaration.' }
    $file = Join-Path 'C:/WorkshopToolchain' $package.fileName
    if ((Get-FileHash -LiteralPath $file -Algorithm $package.hashAlgorithm).Hash -ine $package.hash) { throw "Guest kit hash mismatch: $($package.id)" }
}
[IO.Directory]::CreateDirectory($tools) | Out-Null
$dotnetPackage = $manifest.packages | Where-Object id -EQ 'dotnet'
$nodePackage = $manifest.packages | Where-Object id -EQ 'node'
$gitPackage = $manifest.packages | Where-Object id -EQ 'git'
Expand-Archive -LiteralPath (Join-Path 'C:/WorkshopToolchain' $dotnetPackage.fileName) -DestinationPath "$tools/dotnet"
Expand-Archive -LiteralPath (Join-Path 'C:/WorkshopToolchain' $nodePackage.fileName) -DestinationPath "$tools/node"
$extract = Start-Process -FilePath (Join-Path 'C:/WorkshopToolchain' $gitPackage.fileName) -ArgumentList @('-y', '-oC:\WorkshopTools\git') -PassThru -Wait
try { if ($extract.ExitCode -ne 0) { throw 'PortableGit guest extraction failed.' } } finally { $extract.Dispose() }
$node = "$tools/node/node-v$($nodePackage.version)-win-x64"
$env:PATH = "$tools/dotnet;$node;$tools/git/cmd;$tools/git/bin;" + $env:PATH
$env:DOTNET_ROOT = "$tools/dotnet"
$env:DOTNET_CLI_HOME = "$tools/dotnet-home"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:NUGET_PACKAGES = "$tools/nuget-packages"
$env:NUGET_HTTP_CACHE_PATH = "$tools/nuget-http-cache"
$env:GIT_CONFIG_NOSYSTEM = '1'
$env:GIT_TERMINAL_PROMPT = '0'
$env:npm_config_cache = "$tools/npm-cache"
$env:npm_config_update_notifier = 'false'
function Invoke-Tool([string]$Path, [string[]]$Arguments) {
    $text = & $Path @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Guest tool failed: $Path (exit $LASTEXITCODE)" }
    return ($text -join "`n").Trim()
}
$sdkVersion = Invoke-Tool "$tools/dotnet/dotnet.exe" @('--version')
$nodeVersion = Invoke-Tool "$node/node.exe" @('--version')
$gitVersion = Invoke-Tool "$tools/git/cmd/git.exe" @('--version')
$npmVersion = Invoke-Tool "$node/npm.cmd" @('--version')
$bashVersion = Invoke-Tool "$tools/git/bin/bash.exe" @('--version')
if ($sdkVersion -ne $dotnetPackage.version -or $nodeVersion -ne ('v' + $nodePackage.version) -or $gitVersion -ne ('git version ' + $gitPackage.version)) { throw 'Guest tool versions do not match the reviewed kit.' }
$project = 'C:/WorkshopWorkspace/dotnet-proof'
[void](Invoke-Tool "$tools/dotnet/dotnet.exe" @('new','console','--framework','net10.0','--no-restore','--output',$project))
[IO.File]::WriteAllText((Join-Path $project 'NuGet.Config'), '<configuration><packageSources><clear /></packageSources></configuration>')
[IO.File]::WriteAllText((Join-Path $project 'Directory.Build.targets'), '<Project><Target Name="OwnedHook" AfterTargets="Build"><WriteLinesToFile File="$(MSBuildProjectDirectory)/hook-proof.txt" Lines="ordinary-msbuild-hook" Overwrite="true" /></Target></Project>')
[void](Invoke-Tool "$tools/dotnet/dotnet.exe" @('restore',$project,'--configfile',(Join-Path $project 'NuGet.Config')))
[void](Invoke-Tool "$tools/dotnet/dotnet.exe" @('build',$project,'--no-restore'))
$application = Invoke-Tool "$tools/dotnet/dotnet.exe" @((Join-Path $project 'bin/Debug/net10.0/dotnet-proof.dll'))
if ($application -ne 'Hello, World!' -or [IO.File]::ReadAllText((Join-Path $project 'hook-proof.txt')).Trim() -ne 'ordinary-msbuild-hook') { throw 'Ordinary guest build/run/MSBuild hook failed.' }
$nodeResult = Invoke-Tool "$node/node.exe" @('-p','21*2')
if ($nodeResult -ne '42') { throw 'Guest Node command failed.' }
[void](Invoke-Tool "$tools/git/cmd/git.exe" @('-c','init.defaultBranch=main','init','C:/WorkshopWorkspace/git-proof'))
$result = @{ passed=$true; dotnet=$sdkVersion; node=$nodeVersion; npm=$npmVersion; git=$gitVersion; bash=$bashVersion;
    application=$application; ordinaryMsbuildHook=$true; nodeCommandResult=42; hostInstalled=$false;
    limitations=@('Owned offline guest toolchain only. Not production plugin/rebase/UI E2E or SessionManagement integration.', 'No network/package download, plugin install, push, user repositories or credentials are provided.') }
[IO.File]::WriteAllText('C:/WorkshopWorkspace/toolchain-result.json.tmp', ($result | ConvertTo-Json -Depth 5))
[IO.File]::Move('C:/WorkshopWorkspace/toolchain-result.json.tmp', 'C:/WorkshopWorkspace/toolchain-result.json')
Write-Output 'PASS guest-only offline portable .NET build/run/hook, Node/npm and Git/Bash.'
