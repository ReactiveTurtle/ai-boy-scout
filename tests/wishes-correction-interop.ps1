#requires -Version 7.5
param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
if (Test-Path -LiteralPath $Output) { throw 'Use an absent private output.' }
& dotnet run --project "$PSScriptRoot/WishCorrectionInterop/WishCorrectionInterop.csproj" -- $Output
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$golden=Get-Content -Raw -LiteralPath (Join-Path $Output 'golden.json')|ConvertFrom-Json -DateKind String
$results=@(foreach($vector in $golden.vectors){
    [string[]]$tuple=@($vector.tuple)
    $json=[System.Text.Json.JsonSerializer]::Serialize[string[]]($tuple,[System.Text.Json.JsonSerializerOptions]::new())
    $bytes=[Text.Encoding]::UTF8.GetBytes($json)
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    if ($json -cne $vector.serialized -or $hash -cne $vector.fingerprint) { throw 'G1/.NET10 versus actual PowerShell STJ byte interoperability differs; STOP without protocol change.' }
    [ordered]@{serializedBytes=$bytes.Length;fingerprint=$hash;matchesActualG1=$true}
})
@{passed=$true;vectors=$results.Count;normalizationFixedPoints=@($golden.paths).Count;actualG1NetRuntime=$golden.runtime;powerShell=$PSVersionTable.PSVersion.ToString();powerShellNetRuntime=[Environment]::Version.ToString();results=$results;nativeCalls=0;journalWrites=0;notAuthorityResearch=$true}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $Output 'result.json') -Encoding utf8
Write-Host "PASS G1 actual PowerShell interoperability ($($results.Count) vectors): $Output"
$global:LASTEXITCODE=0
