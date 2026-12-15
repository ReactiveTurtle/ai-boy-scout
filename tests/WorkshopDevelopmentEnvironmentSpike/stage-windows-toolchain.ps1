$ErrorActionPreference = 'Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$manifestFile = Join-Path $PSScriptRoot 'windows-toolchain.lock.json'
$manifest = Get-Content -LiteralPath $manifestFile -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1 -or $manifest.architecture -ne 'win-x64' -or $manifest.packages.Count -ne 3) { throw 'Expected the fixed reviewed Windows x64 kit.' }
$curl = (Get-Command curl.exe -ErrorAction Stop).Source
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../../artifacts/plugin-workshop/windows-toolchain-' + [Guid]::NewGuid().ToString('N'))))
[IO.Directory]::CreateDirectory($root) | Out-Null
Copy-Item -LiteralPath $manifestFile -Destination (Join-Path $root 'windows-toolchain.lock.json')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'windows-toolchain-guest.ps1') -Destination (Join-Path $root 'bootstrap.ps1')
$receipts = @()
foreach ($package in $manifest.packages) {
    if ($package.id -notin @('dotnet','node','git') -or $package.fileName -cnotmatch '^[A-Za-z0-9._-]+$' -or
        $package.hashAlgorithm -notin @('SHA256','SHA512') -or $package.url -cnotmatch '^https://(builds\.dotnet\.microsoft\.com|nodejs\.org|github\.com)/') { throw 'Unreviewed kit declaration.' }
    $file = Join-Path $root $package.fileName
    Write-Output ('Downloading fixed ' + $package.id + ' ' + $package.version + ' (no installation or binary execution on host).')
    & $curl --fail --location --proto '=https' --proto-redir '=https' --tlsv1.2 --max-time 900 --silent --show-error --output ($file + '.partial') $package.url
    if ($LASTEXITCODE -ne 0) { throw "Download failed for $($package.id); partial file retained in $root. No automatic retry or fallback URL." }
    $hash = (Get-FileHash -LiteralPath ($file + '.partial') -Algorithm $package.hashAlgorithm).Hash
    if ($hash -ine $package.hash) { throw "Publisher hash mismatch for $($package.id); file is not approved for guest use." }
    [IO.File]::Move($file + '.partial', $file)
    $receipts += [pscustomobject]@{ id=$package.id; version=$package.version; fileName=$package.fileName; hashAlgorithm=$package.hashAlgorithm; hash=$hash; bytes=(Get-Item -LiteralPath $file).Length; source=$package.url }
}
@{ staged=$true; executedOnHost=$false; installedOnHost=$false; packages=$receipts;
    limitation='Publisher hash verification only. Windows Sandbox runtime, extraction and toolchain execution remain unverified until the separately agreed reboot and guest probe.'
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $root 'staging-result.json') -Encoding UTF8
Write-Output "PASS staged portable Windows SDK/Node/Git with publisher hashes; no host extraction/installation/execution. $root"
