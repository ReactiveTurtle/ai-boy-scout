$ErrorActionPreference = 'Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
foreach ($name in @('run.ps1', 'windows.ps1', 'windows-guest.ps1')) {
    $tokens = $null
    $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot $name), [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw ($errors | Out-String) }
}
Write-Output 'PASS syntax only: Linux/Windows host/Windows guest probe scripts. Windows Sandbox runtime not executed.'
