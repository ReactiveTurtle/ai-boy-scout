param([switch]$Browser, [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug', [string]$PackageOutput, [string]$ExistingPackage, [switch]$NormalChrome)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if ($Browser -and -not $env:PLAYWRIGHT_MODULE) {
    $module = Join-Path $env:LOCALAPPDATA 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'
    if (-not (Test-Path -LiteralPath $module)) { throw 'Set PLAYWRIGHT_MODULE to an installed Playwright index.mjs. Google Chrome must be installed.' }
    $env:PLAYWRIGHT_MODULE = $module
}
if ($NormalChrome) { $env:EXTERNAL_CHAT_CHROME_MODE = 'normal' }
if ($ExistingPackage) { $packages = $ExistingPackage }
else {
    $packages = if ($PackageOutput) { $PackageOutput } else { 'artifacts/external-chat-packages-' + [Guid]::NewGuid().ToString('N') }
    & ./scripts/publish-plugins.ps1 -PluginId development-chat -Output $packages -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$arguments = @($packages)
if ($Browser) { $arguments += '--browser' }
dotnet run --configuration $Configuration --project tests/ExternalChatSessionsSmoke -- @arguments
exit $LASTEXITCODE
