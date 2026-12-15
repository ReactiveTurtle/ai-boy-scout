param([switch]$Foreground)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "todograph-administrator.ps1")
$elevationArguments = @()
if ($Foreground) { $elevationArguments += "-Foreground" }
Invoke-TodoGraphAdministrator -ScriptPath $PSCommandPath -ScriptArguments $elevationArguments

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$apiDll = Join-Path $repositoryRoot "artifacts\todo-graph\TodoGraph.Api.dll"
$verificationWrapper = Join-Path $repositoryRoot "scripts\invoke-verify.ps1"
if (-not (Test-Path -LiteralPath $verificationWrapper)) {
    throw "Original workspace verification wrapper was not found: $verificationWrapper"
}
# Host-owned absolute path; a copy under publish would acquire a DIFFERENT workspace lock.
$env:Recovery__VerificationWrapper = $verificationWrapper
$env:Workshop__TodoGraphDirectory = $repositoryRoot

if (-not (Test-Path -LiteralPath $apiDll)) {
    throw "Published TodoGraph.Api.dll was not found: $apiDll"
}

$dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
if ($Foreground) {
    & $dotnet $apiDll --contentRoot (Split-Path -Parent $apiDll) --urls "http://127.0.0.1:5207"
    exit $LASTEXITCODE
}

. (Join-Path $PSScriptRoot 'todograph-launcher-log.ps1')
$logDirectory = Get-TodoGraphLogDirectory
$env:TODOGRAPH_LOG_DIRECTORY = $logDirectory
Write-TodoGraphLauncherLog -Directory $logDirectory -Message 'Starting TodoGraph.Api'
$previousErrorPreference = $ErrorActionPreference
try {
    # Windows PowerShell wraps native stderr in ErrorRecord; still capture it when
    # the runtime fails before the managed host logger can initialize.
    $ErrorActionPreference = 'Continue'
    & $dotnet $apiDll --contentRoot (Split-Path -Parent $apiDll) --urls "http://127.0.0.1:5207" 2>&1 |
        ForEach-Object { Write-TodoGraphLauncherLog -Directory $logDirectory -Message ([string]$_) }
    $exitCode = $LASTEXITCODE
} finally { $ErrorActionPreference = $previousErrorPreference }
Write-TodoGraphLauncherLog -Directory $logDirectory -Message "TodoGraph.Api stopped with exit code $exitCode"
exit $exitCode
