param([Parameter(Mandatory = $true)][string]$BinaryDirectory)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
. (Join-Path (Get-Location) 'scripts/todograph-plugin-installation.ps1')
$root = Join-Path (Get-Location) ('artifacts/mutation-guard-package/' + [Guid]::NewGuid().ToString('N'))
$package = Join-Path $root 'package'
[IO.Directory]::CreateDirectory($package) | Out-Null
foreach ($file in [IO.Directory]::EnumerateFiles($BinaryDirectory)) { [IO.File]::Copy($file, (Join-Path $package ([IO.Path]::GetFileName($file)))) }
$manifest = @{ id='mutation-owner'; name='Own mutation package'; version='1.0.0'; apiVersion=1; assembly='RuntimeFixture.dll'; runtimeMode='isolated-v1'; contributions=@(); exports=@('worktree-mutation-guard-v1') }
$installed = Join-Path $root 'never-installed'
$manifest | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $package 'plugin.json') -Encoding utf8
$prepared = New-TodoGraphPluginInstallation -PackagePath $package -InstalledDirectory $installed -StageDirectory (Join-Path $root 'valid-stage') -ProjectId ([Guid]'11111111-1111-1111-1111-111111111111') -ProjectName 'Own fixture'
if ($prepared.Id -cne 'mutation-owner' -or (Test-Path $installed)) { throw 'Package snapshot installed code or changed identity.' }
$cases = @(@{Name='unknown';Exports=@('worktree-mutation-guard-v99')}, @{Name='case';Exports=@('Worktree-mutation-guard-v1')}, @{Name='duplicate';Exports=@('worktree-mutation-guard-v1','worktree-mutation-guard-v1')})
foreach ($case in $cases) {
    $manifest.exports = $case.Exports
    $manifest | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $package 'plugin.json') -Encoding utf8
    $refused = $false
    try { $null = New-TodoGraphPluginInstallation -PackagePath $package -InstalledDirectory $installed -StageDirectory (Join-Path $root $case.Name) -ProjectId ([Guid]'11111111-1111-1111-1111-111111111111') -ProjectName 'Own fixture' }
    catch { if ($_.Exception.Message -notlike '*Unsupported exports*') { throw }; $refused = $true }
    if (-not $refused) { throw "Invalid export accepted: $($case.Name)" }
}
@{passed=$true;metadataOnly=$true;installed=$false;validSnapshot=$true;unknownCaseDuplicateRefused=$true} | ConvertTo-Json | Set-Content (Join-Path $root 'result.json') -Encoding utf8
Write-Output "PASS mutation guard package metadata only: $root"
