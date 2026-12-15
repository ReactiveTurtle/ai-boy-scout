param([Parameter(Mandatory=$true)][string]$OutputPath, [switch]$RunOriginal)
$ErrorActionPreference = 'Stop'
Start-Transcript -LiteralPath $OutputPath -Force | Out-Null
try {
    $repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [System.Security.Principal.WindowsPrincipal]::new($identity)
    [pscustomobject]@{ Identity=$identity.Name; Elevated=$principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator); LocalAppData=$env:LOCALAPPDATA; Root=$repository } | Format-List
    . (Join-Path $repository 'scripts/todograph-administrator.ps1')
    Invoke-TodoGraphAdministrator -ScriptPath $PSCommandPath -ScriptArguments @('-OutputPath', "`"$OutputPath`"")
    $dll = Join-Path $repository 'artifacts/todo-graph/TodoGraph.Api.dll'
    $wrapper = Join-Path $repository 'scripts/invoke-verify.ps1'
    if (-not (Test-Path -LiteralPath $dll)) { throw "Published DLL missing: $dll" }
    if (-not (Test-Path -LiteralPath $wrapper)) { throw "Wrapper missing: $wrapper" }
    Get-Command dotnet.exe -ErrorAction Stop | Select-Object Source,CommandType | Format-List
    Write-Host 'PASS: scheduled-context launcher prerequisites. NO application process started.'
    if ($RunOriginal) {
        Write-Host 'Bounded diagnostic invocation of the original launcher; this task is NOT a permanent fallback.'
        & (Join-Path $repository 'scripts/run-todograph-api-background.ps1') *>&1 | ForEach-Object { Write-Output $_ }
        exit $LASTEXITCODE
    }
} catch {
    $_ | Format-List * -Force
    exit 1
} finally { Stop-Transcript | Out-Null }
