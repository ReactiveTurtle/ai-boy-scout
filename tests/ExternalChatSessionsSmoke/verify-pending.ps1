param(
    [Parameter(Mandatory=$true)][string]$UiPackagePath,
    [Parameter(Mandatory=$true)][string]$Output,
    [switch]$WorkTurn,
    [switch]$Continuation
)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (Test-Path -LiteralPath $Output) { throw 'Use an absent private fixture output.' }
$original=Get-Content -Raw -LiteralPath (Join-Path $UiPackagePath 'plugin.json') | ConvertFrom-Json
if ($original.id -cne 'development-chat' -or $original.version -cne '1.3.4') { throw 'Select the original external development-chat 1.3.4 UI artifact, not installed data.' }
$ui=Join-Path $UiPackagePath 'ui'
if (!(Test-Path (Join-Path $ui 'main.js'))) { throw 'Original immutable UI is unavailable.' }
if (Get-ChildItem -LiteralPath $UiPackagePath -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) { throw 'Fixture package must be plain.' }
$package=Join-Path $Output 'development-chat'
dotnet publish src/Plugins/DevelopmentChat/DevelopmentChat.Plugin.csproj -c Debug -o $package
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item -LiteralPath 'src/Plugins/DevelopmentChat/plugin.json' -Destination (Join-Path $package 'plugin.json')
# Only unchanged UI assets in a PRIVATE API fixture; not a publishable new production artifact.
Copy-Item -LiteralPath $ui -Destination (Join-Path $package 'ui') -Recurse
if ($WorkTurn -and $Continuation) { throw 'Choose one private selector.' }
$selector=if ($Continuation) { '--continuation' } elseif ($WorkTurn) { '--workturn' } else { '--pending' }
dotnet run --project tests/ExternalChatSessionsSmoke -- $selector $Output
exit $LASTEXITCODE
