$ErrorActionPreference = "Stop"

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$webAppDirectory = Join-Path $repositoryRoot "src\TodoGraph.WebApp"
$webAppCli = Join-Path $webAppDirectory "node_modules\@angular\cli\bin\ng.js"
$logDirectory = Join-Path $env:LOCALAPPDATA "todo-graph-v2\logs"
$logFile = Join-Path $logDirectory "webapp.log"

if (-not (Test-Path -LiteralPath $webAppCli)) {
    throw "Angular CLI entry point was not found: $webAppCli"
}

New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
$node = (Get-Command node.exe -ErrorAction Stop).Source
"[$(Get-Date -Format o)] Starting TodoGraph.WebApp" *>> $logFile
$logStamp = Get-Date -Format "yyyyMMdd-HHmmssfff"
$stdoutLog = Join-Path $logDirectory "webapp-$logStamp.stdout.log"
$stderrLog = Join-Path $logDirectory "webapp-$logStamp.stderr.log"
$arguments = "`"$webAppCli`" serve --host 127.0.0.1 --port 4200"
$process = Start-Process -FilePath $node -ArgumentList $arguments -WorkingDirectory $webAppDirectory `
    -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog

$deadline = (Get-Date).AddSeconds(30)
$listener = $null
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
    $listener = Get-NetTCPConnection -State Listen -LocalPort 4200 -ErrorAction SilentlyContinue |
        Where-Object { $_.OwningProcess -eq $process.Id }
    if ($listener) { break }
    if (-not (Get-Process -Id $process.Id -ErrorAction SilentlyContinue)) { break }
}

if (-not $listener) {
    if (Get-Process -Id $process.Id -ErrorAction SilentlyContinue) {
        & taskkill.exe /PID $process.Id /T /F | Out-Null
    }
    throw "TodoGraph.WebApp did not bind port 4200. See $stdoutLog and $stderrLog."
}

"[$(Get-Date -Format o)] TodoGraph.WebApp started as detached Node process $($process.Id) on port 4200. Logs: $stdoutLog; $stderrLog" *>> $logFile
