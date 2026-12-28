param(
    [Parameter(Mandatory=$true)][string]$PublicFixture,
    [Parameter(Mandatory=$true)][string]$Metadata227,
    [Parameter(Mandatory=$true)][string]$Metadata267,
    [Parameter(Mandatory=$true)][string]$UiPackagePath,
    [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (Test-Path -LiteralPath $Output) { throw 'Use a new private output.' }
$original=Get-Content -Raw -LiteralPath (Join-Path $UiPackagePath 'plugin.json') | ConvertFrom-Json
if ($original.id -cne 'development-chat' -or
    !(Test-Path -LiteralPath (Join-Path $UiPackagePath 'ui/main.js')) -or
    @(Get-ChildItem -LiteralPath $UiPackagePath -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
    throw 'Select an existing immutable external development-chat package with plain UI files, not installed data.'
}
$env:CONTINUATION_OPENAPI_FIXTURE=$PublicFixture
$env:CONTRACT_INSPECTION_OPENAPI_FIXTURE=$PublicFixture
$env:OPENCODE_227_METADATA_FIXTURE=$Metadata227
$env:OPENCODE_267_METADATA_FIXTURE=$Metadata267
# Existing WorkTurn/Pending suites use their committed independent golden snapshots.
Remove-Item Env:WORKTURN_FACTS_OPENAPI_FIXTURE,Env:PENDING_FACTS_OPENAPI_FIXTURE,Env:PENDING_FACTS_IDENTITY_SCHEMA_GOLDEN,Env:WORKTURN_DUPLICATE_JSON_ONLY,Env:PENDING_FACTS_COVERAGE_ONLY,Env:PENDING_FACTS_IDENTITY_SCHEMA_ONLY -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $Output | Out-Null
$originalHashes=@(Get-ChildItem -LiteralPath $UiPackagePath -Recurse -File | ForEach-Object {
    [pscustomobject]@{path=$_.FullName;hash=(Get-FileHash -LiteralPath $_.FullName).Hash}
})
$package=Join-Path $Output 'compiled/development-chat'
dotnet publish src/Plugins/DevelopmentChat/DevelopmentChat.Plugin.csproj -c Debug -o $package
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item -LiteralPath 'src/Plugins/DevelopmentChat/plugin.json' -Destination (Join-Path $package 'plugin.json')
# Private API fixture only: unchanged external UI is a manifest placeholder, not a release.
Copy-Item -LiteralPath (Join-Path $UiPackagePath 'ui') -Destination (Join-Path $package 'ui') -Recurse
$steps=[Collections.Generic.List[object]]::new()
foreach($selector in @('--compatibility-267','--compatibility-227','--continuation-267','--continuation-227','--continuation','--workturn','--pending','--contract-inspection','--queued-input')) {
    $name=$selector.TrimStart('-')
    $log=Join-Path $Output "$name.log"
    if ($name.StartsWith('compatibility-')) {
        dotnet run --project tests/ExternalChatSessionsSmoke -- $selector 2>&1 | Tee-Object -FilePath $log
    } else {
        $target=Join-Path $Output $name
        New-Item -ItemType Directory -Path $target | Out-Null
        Copy-Item -LiteralPath $package -Destination (Join-Path $target 'development-chat') -Recurse
        dotnet run --project tests/ExternalChatSessionsSmoke -- $selector $target 2>&1 | Tee-Object -FilePath $log
    }
    $code=$LASTEXITCODE
    $steps.Add([pscustomobject]@{selector=$selector;exitCode=$code;finishedAt=[DateTimeOffset]::UtcNow.ToString('o')})
    $steps | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'results.json') -Encoding utf8
    if ($code -ne 0) { exit $code }
}
foreach($entry in $originalHashes) { if ((Get-FileHash -LiteralPath $entry.path).Hash -cne $entry.hash) { throw 'Original immutable package changed.' } }
git diff --check
exit $LASTEXITCODE
