param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$owned = [IO.Path]::GetFullPath('artifacts')
$Output = [IO.Path]::GetFullPath($Output)
if (-not $Output.StartsWith($owned + '\tasks-plugin\', [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $Output)) {
    throw 'Use a new fixture directory below artifacts/tasks-plugin.'
}
. "$PSScriptRoot/../../scripts/todograph-plugin-installation.ps1"
Assert-TodoGraphPlainPluginPath $Output

function Must-Reject([scriptblock]$Action, [string]$Message) {
    try { & $Action } catch { if ($_.Exception.Message -like "*$Message*") { return }; throw }
    throw "Expected rejection: $Message"
}
function Manifest([string]$Field = '', [string]$Slot = 'repository.row-tags') {
    @"
{"id":"owned-tag-fixture","name":"Fixture","apiVersion":1,"version":"1.0.0","runtimeMode":"isolated-v1","assembly":"Fixture.dll","contributions":[{"slot":"$Slot","entry":"ui/main.js","element":"tg-fixture"$Field}]}
"@
}

foreach ($test in @('', ',"optionalInformation":false', ',"optionalInformation":true')) {
    Assert-TodoGraphPluginContributions ((Manifest $test) | ConvertFrom-Json)
}
foreach ($invalid in @(',"optionalInformation":"true"', ',"optionalInformation":null', ',"optionalInformation":1', ',"optionalInformation":[]')) {
    Must-Reject { Assert-TodoGraphPluginContributions ((Manifest $invalid) | ConvertFrom-Json) } 'exact optionalInformation boolean'
}
Must-Reject { Assert-TodoGraphPluginContributions ((Manifest ',"OptionalInformation":true') | ConvertFrom-Json) } 'Unknown UI contribution field'
Must-Reject { Assert-TodoGraphPluginContributions ((Manifest ',"optionalInformation":false' 'repository.row-actions') | ConvertFrom-Json) } 'repository.row-tags only'
Write-Host 'PASS actual installer validator: only exact boolean on repository.row-tags; omission allowed.'

$before = Join-Path $Output before
$after = Join-Path $Output after
[IO.Directory]::CreateDirectory($before) | Out-Null
[IO.Directory]::CreateDirectory($after) | Out-Null
function Write-FixtureManifest($Directory, $Text) { [IO.File]::WriteAllText((Join-Path $Directory 'plugin.json'), $Text) }
Write-FixtureManifest $before (Manifest)
Write-FixtureManifest $after ((Manifest ',"optionalInformation":false').Replace('1.0.0', '1.0.1'))
Must-Reject { Assert-TodoGraphUpdateRequiresHost $before $after } 'Compatible isolated backend update requires'
Write-FixtureManifest $after ((Manifest ',"optionalInformation":true').Replace('1.0.0', '1.0.1'))
Assert-TodoGraphUpdateRequiresHost $before $after # Not a compatible-update-only package; no installation or update runs.
Write-FixtureManifest $before (Manifest ',"optionalInformation":true')
Must-Reject { Assert-TodoGraphUpdateRequiresHost $before $after } 'Compatible isolated backend update requires'
Write-Host 'PASS host-update routing guard: omitted equals false, true is a contract change, unchanged true remains scoped-compatible.'
