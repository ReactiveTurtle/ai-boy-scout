param([switch]$Browser, [switch]$NormalChrome, [string]$PackageOutput, [string]$ExistingPackage)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with the exact session ID.' }
if ($ExistingPackage) { $packages = $ExistingPackage }
else {
    $packages = if ($PackageOutput) { $PackageOutput } else { 'artifacts/coordinator-chat-' + [Guid]::NewGuid().ToString('N') }
    & ./scripts/publish-plugins.ps1 -PluginId development-chat -Output $packages -Configuration Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$env:DEVELOPMENT_CHAT_PACKAGE_ROOT = [IO.Path]::GetFullPath($packages)
if ($NormalChrome) { $env:EXTERNAL_CHAT_CHROME_MODE = 'normal' }
if ($Browser) { dotnet run --configuration Release --project tests/DevelopmentDialogueSmoke -- --coordinator-browser }
else { dotnet run --configuration Release --project tests/DevelopmentDialogueSmoke }
exit $LASTEXITCODE
