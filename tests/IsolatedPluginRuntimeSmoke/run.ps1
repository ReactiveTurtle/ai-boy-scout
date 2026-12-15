$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/isolated-plugin-runtime/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
foreach ($case in @(
    @{ Folder='v1'; Id='isolated-proof'; Version='1.0.0'; Export='false'; Unsafe='false' },
    @{ Folder='v2'; Id='isolated-proof'; Version='1.1.0'; Export='false'; Unsafe='false' },
    @{ Folder='legacy'; Id='legacy-proof'; Version='1.0.0'; Export='false'; Unsafe='false' },
    @{ Folder='worker'; Id='worker-proof'; Version='1.0.0'; Export='false'; Unsafe='false' },
    @{ Folder='worker-v2'; Id='worker-proof'; Version='1.1.0'; Export='false'; Unsafe='false' },
    @{ Folder='export'; Id='export-proof'; Version='1.0.0'; Export='true'; Unsafe='false' },
    @{ Folder='unsafe'; Id='unsafe-proof'; Version='1.0.0'; Export='false'; Unsafe='true' },
    @{ Folder='guard-v1'; Id='guard-proof'; Version='1.0.0'; Guard='scoped' },
    @{ Folder='guard-v2'; Id='guard-proof'; Version='1.1.0'; Guard='scoped' },
    @{ Folder='guard-changed-contract'; Id='guard-proof'; Version='1.2.0'; Guard='changed-contract' },
    @{ Folder='guard-duplicate'; Id='guard-proof'; Version='1.0.0'; Guard='duplicate' },
    @{ Folder='guard-keyed'; Id='guard-proof'; Version='1.0.0'; Guard='keyed' },
    @{ Folder='guard-singleton'; Id='guard-proof'; Version='1.0.0'; Guard='singleton' },
    @{ Folder='guard-wrong-id'; Id='guard-proof'; Version='1.0.0'; Guard='wrong-id' },
    @{ Folder='guard-empty-contract'; Id='guard-proof'; Version='1.0.0'; Guard='empty-contract' },
    @{ Folder='engine-v1'; Id='engine-proof'; Version='1.0.0'; Launch='engine' },
    @{ Folder='engine-v2'; Id='engine-proof'; Version='1.1.0'; Launch='engine' },
    @{ Folder='marker'; Id='development-chat'; Version='1.0.0'; Launch='marker' },
    @{ Folder='provider'; Id='provider-proof'; Version='1.0.0'; Launch='provider' }
)) {
    dotnet publish tests/IsolatedPluginRuntimeSmoke/Fixture/RuntimeFixture.csproj -c Release `
        "-p:FixtureVersion=$($case.Version)" "-p:FixturePluginId=$($case.Id)" "-p:ExportHostService=$($case.Export)" "-p:UnsafeBinding=$($case.Unsafe)" "-p:GuardExport=$($case.Guard)" "-p:LaunchExport=$($case.Launch)" -o (Join-Path $root $case.Folder)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
dotnet run --project tests/IsolatedPluginRuntimeSmoke/IsolatedPluginRuntimeSmoke.csproj -c Release -- $root
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/IsolatedPluginRuntimeSmoke/IsolatedPluginRuntimeSmoke.csproj -c Release -- --guards $root
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/IsolatedPluginRuntimeSmoke/IsolatedPluginRuntimeSmoke.csproj -c Release -- --engines $root
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/IsolatedPluginRuntimeSmoke/IsolatedPluginRuntimeSmoke.csproj -c Release -- --imports $root
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/IsolatedPluginRuntimeSmoke/IsolatedPluginRuntimeSmoke.csproj -c Release -- --providers $root
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/IsolatedPluginRuntimeSmoke/IsolatedPluginRuntimeSmoke.csproj -c Release -- --transaction $root
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet build src/AppHost/AppHost.csproj -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/IsolatedPluginRuntimeSmoke/IsolatedPluginRuntimeSmoke.csproj -c Release -- --maintenance $root
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $PSScriptRoot 'contracts.ps1') -Root $root
exit $LASTEXITCODE
