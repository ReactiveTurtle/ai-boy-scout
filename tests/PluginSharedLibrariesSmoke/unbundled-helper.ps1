$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$repo = (Get-Location).Path
$root = Join-Path $repo ('artifacts/plugin-shared-unbundled/' + [Guid]::NewGuid().ToString('N'))
$runner = Join-Path $root 'runner'
New-Item -ItemType Directory -Path $runner -Force | Out-Null
dotnet publish tests/PluginSharedLibrariesSmoke/Fixture/SharedFixture.csproj -c Release -o (Join-Path $root 'fixture')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
[IO.File]::Copy((Join-Path $PSScriptRoot 'unbundled-helper.cs.txt'), (Join-Path $runner 'Program.cs'))
$hostProject = [Security.SecurityElement]::Escape((Join-Path $repo 'src/Plugins/Host/TodoGraph.Plugins.Host.csproj'))
$commonProject = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'Common/Owned.Common.csproj'))
$unlistedProject = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'Unlisted/Owned.Unlisted.csproj'))
$project = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /><ProjectReference Include="$hostProject" /><ProjectReference Include="$commonProject" /><ProjectReference Include="$unlistedProject" /></ItemGroup>
</Project>
"@
$projectPath = Join-Path $runner 'UnbundledHelperProbe.csproj'
[IO.File]::WriteAllText($projectPath, $project)
Write-Host "Unbundled helper probe artifacts: $root"
dotnet run --project $projectPath -c Release -- (Join-Path $root 'fixture') (Join-Path $root 'scenario')
exit $LASTEXITCODE
