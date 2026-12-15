param([ValidatePattern('^[a-zA-Z0-9-]+$')][string]$Attempt = ('run-' + [Guid]::NewGuid().ToString('N')), [switch]$WithoutBrowser, [string]$ExistingPackage, [string]$OutputRoot = 'artifacts/boy-scout-plugin-checks')
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$env:PLAYWRIGHT_MODULE = 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'
$env:BOY_SCOUT_NORMAL_CHROME = 'true'
if (-not (Test-Path -LiteralPath $env:PLAYWRIGHT_MODULE)) { throw 'The previously discovered Playwright package is unavailable.' }
$root = $OutputRoot
if ($ExistingPackage) { $package = $ExistingPackage }
else {
    & ./scripts/publish-plugins.ps1 -PluginId boy-scout -Output "$root/prepared-$Attempt"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $package = "$root/prepared-$Attempt/boy-scout"
}
node tests/BoyScoutPluginSmoke/migration.mjs "$root/migration-$Attempt"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($WithoutBrowser) {
    dotnet run --project tests/BoyScoutPluginSmoke -- $package "$root/runtime-$Attempt"
} else {
    dotnet run --project tests/BoyScoutPluginSmoke -- $package "$root/runtime-$Attempt" --browser
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish src/BoyScout.Mcp/BoyScout.Mcp.csproj -c Release -o "$root/mcp-$Attempt"
exit $LASTEXITCODE
