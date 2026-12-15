$ErrorActionPreference = 'Stop'
# This file is a GUEST-only probe. Never shut down or change the Windows host.
if ($env:USERNAME -ne 'WDAGUtilityAccount' -or !(Test-Path -LiteralPath 'C:/WorkshopInput/core-canary.txt')) {
    throw 'This owned probe must run only inside its Windows Sandbox guest.'
}
$result = @{ passed=$false; scope='owned Windows Sandbox fixture only'; error=$null }
try {
    if ([IO.File]::ReadAllText('C:/WorkshopInput/core-canary.txt') -ne 'owned-windows-core-canary') { throw 'Read-only canary does not match.' }
    $writeRefused = $false
    try { [IO.File]::WriteAllText('C:/WorkshopInput/core-canary.txt', 'forbidden') }
    catch [UnauthorizedAccessException] { $writeRefused = $true }
    catch [IO.IOException] { $writeRefused = $true }
    if (!$writeRefused) { throw 'Windows Sandbox did not reject a write to its read-only input mapping.' }
    Set-Location 'C:/WorkshopWorkspace'
    [IO.File]::WriteAllText('C:/WorkshopWorkspace/generated.ps1', 'param([int]$Value) $Value * 2')
    $value = & "$PSHOME/powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File 'C:/WorkshopWorkspace/generated.ps1' -Value 21
    if ($LASTEXITCODE -ne 0 -or $value -ne '42') { throw 'Ordinary generated Windows PowerShell script failed.' }
    & "$env:SystemRoot/System32/cmd.exe" /d /c 'echo native-windows-command>cmd-result.txt'
    if ($LASTEXITCODE -ne 0 -or [IO.File]::ReadAllText('C:/WorkshopWorkspace/cmd-result.txt').Trim() -ne 'native-windows-command') { throw 'Ordinary native Windows child command failed.' }
    $result = @{ passed=$true; scope='owned Windows Sandbox fixture only'; sdkWriteRefused=$writeRefused;
        powershellScriptResult=42; nativeCommandResult='native-windows-command';
        osVersion=[Environment]::OSVersion.Version.ToString(); user=$env:USERNAME;
        limitations=@('Not .NET10/Node/Git provisioning or native plugin E2E proof.', 'No network, host project folders, clipboard, SessionManagement or workshop command integration.') }
} catch { $result.error = $_.Exception.ToString() }
finally {
    [IO.File]::WriteAllText('C:/WorkshopWorkspace/result.json.tmp', ($result | ConvertTo-Json -Depth 5))
    [IO.File]::Move('C:/WorkshopWorkspace/result.json.tmp', 'C:/WorkshopWorkspace/result.json')
    # This branch is reachable only after the guest account/input guard above.
    & "$env:SystemRoot/System32/shutdown.exe" /s /t 0
}
