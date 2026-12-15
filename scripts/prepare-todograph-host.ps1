param(
    [string]$Output = ('artifacts/todograph-host-prepared/' + [Guid]::NewGuid().ToString('N'))
)

$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1 or the standard update command.' }
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = [IO.Path]::GetFullPath($Output)
$installed = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'artifacts/todo-graph'))
if ($outputRoot -eq $installed -or
    $outputRoot.StartsWith($installed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
    $installed.StartsWith($outputRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Host preparation must not target or contain the installed application. Use a new staging directory.'
}
if (Test-Path -LiteralPath $outputRoot) { throw 'Host preparation output must be a new directory; stale files cannot define a ready build.' }

Push-Location $repositoryRoot
try {
    Write-Host "Preparing TodoGraph host in '$outputRoot'; the installed application remains running."
    & npm.cmd run build:todo-graph
    if ($LASTEXITCODE -ne 0) { throw 'TodoGraph UI build failed; the installed application was not stopped or replaced.' }
    & dotnet.exe publish src/AppHost/AppHost.csproj --configuration Release --output $outputRoot
    if ($LASTEXITCODE -ne 0) { throw 'TodoGraph host publish failed; the installed application was not stopped or replaced.' }
    foreach ($file in @('TodoGraph.Api.dll', 'TodoGraph.Api.deps.json', 'TodoGraph.Api.runtimeconfig.json', 'wwwroot/index.html')) {
        if (-not (Test-Path -LiteralPath (Join-Path $outputRoot $file) -PathType Leaf)) { throw "Prepared host file is missing: $file" }
    }
    if (Test-Path -LiteralPath (Join-Path $outputRoot 'plugins')) { throw 'Host preparation must not contain plugin packages.' }
    Write-Host "Prepared TodoGraph host: $outputRoot. No installed files were changed."
} finally { Pop-Location }
