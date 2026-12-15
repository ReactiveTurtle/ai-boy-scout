$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
foreach ($version in @('1.0.0', '1.1.0')) {
    $target = "artifacts/plugin-update-fixtures/$version"
    dotnet publish tests/Fixtures/UpdatablePlugin/UpdatablePlugin.csproj -c Debug "-p:PluginFixtureVersion=$version" -o $target
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    [IO.Directory]::CreateDirectory((Join-Path $target 'ui')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $target 'ui/main.js'), "// owned update fixture UI $version")
    @{ id = 'updatable-proof'; name = 'Isolated package update fixture'; version = $version; apiVersion = 1; runtimeMode = 'isolated-v1'; assembly = 'UpdatablePlugin.dll'; contributions = @() } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $target 'plugin.json') -Encoding UTF8
}
