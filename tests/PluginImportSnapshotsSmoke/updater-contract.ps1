$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$scriptPath = Join-Path $repository 'scripts/install-todograph-autostart.ps1'
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
$text = [IO.File]::ReadAllText($scriptPath)
function Assert($Value, [string]$Message) { if (-not $Value) { throw $Message }; Write-Host "PASS $Message" }
$import = @($ast.FindAll({ param($node)
    $node -is [Management.Automation.Language.IfStatementAst] -and
    $node.Clauses[0].Item1.Extent.Text -eq '$ImportLegacyData' -and
    $node.Extent.Text.Contains('import-admission.json')
}, $true))
Assert ($import.Count -eq 1) 'One explicit offline import branch exists'
$offset = $import[0].Extent.StartOffset
Assert ($text.IndexOf('& $removeScript -PreserveOpenCodeServer') -lt $offset -and
    $text.IndexOf('$apiPort.Start()') -lt $offset -and $text.IndexOf('Copy-Item -LiteralPath $entry.FullName') -lt $offset) 'Stop, port-free confirmation and prepared host publication precede import preparation'
Assert ($text.IndexOf('& $npm run publish:todo-graph') -lt $text.IndexOf('$stopAttempted = $true')) 'Host preparation completes before the application stop'
Assert ($text.IndexOf('Install-TodoGraphPreparedPluginUpdate $preparedPlugin') -gt $offset -and
    $text.IndexOf('Install-TodoGraphPreparedPlugin $preparedPlugin') -gt $offset -and
    $text.IndexOf('& $startApplication') -gt $offset) 'Import precedes package apply and any package execution'
Assert ($text.Contains('$elevationArguments += "-ImportLegacyData') -and $text.Contains('$command += " -ImportLegacyData')) 'Explicit import source and original operation survive elevation and wrapper forwarding'
Assert ($text.Contains('if (-not $PluginPackagePath -or $RecoverPluginUpdate -or $null -ne $PluginProjectId')) 'Import requires a selected package; recovery/project grant forbidden'

# Execute ONLY the extracted import branch on owned marker fixtures. The real updater,
# administrator helper, process stop, publish, scheduled tasks and production DB never run.
$fixture = Join-Path $repository ('artifacts/plugin-import-updater-contract/' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$branch = [scriptblock]::Create($import[0].Extent.Text)
function Run-OwnedImport([bool]$Stopped, [int]$CliResult, [bool]$Locks) {
    $SessionId = 'owned-import-contract'
    $ImportLegacyData = 'repository-review-v1'; $ImportOperationId = [Guid]::NewGuid()
    $applicationStopped = $Stopped
    $transaction = Join-Path $fixture $ImportOperationId.ToString('N'); [IO.Directory]::CreateDirectory($transaction) | Out-Null
    $preparedPlugin = [PSCustomObject]@{ Id = 'fixture-recipient'; ProjectId = $null; Directory = (Join-Path $transaction 'package') }
    $apiDll = Join-Path $fixture 'owned-api-marker.dll'
    $marker = Join-Path $transaction 'cli-marker.txt'
    function dotnet.exe {
        [IO.File]::WriteAllText($marker, ($args -join '|'))
        $global:LASTEXITCODE = $CliResult
    }
    $priorUpdate = $env:BOY_SCOUT_UPDATE_SESSION; $priorVerify = $env:BOY_SCOUT_VERIFY_SESSION
    $priorMode = $env:BOY_SCOUT_UPDATE_MODE; $priorDb = $env:TODO_GRAPH_DB
    try {
        $env:BOY_SCOUT_UPDATE_SESSION = if ($Locks) { $SessionId } else { '' }
        $env:BOY_SCOUT_VERIFY_SESSION = $SessionId; $env:BOY_SCOUT_UPDATE_MODE = 'Exclusive'
        $env:TODO_GRAPH_DB = Join-Path $fixture 'owned-archive.db'
        $failed = $false
        try { & $branch } catch { $failed = $true }
        Assert ($failed -eq (-not $Stopped -or -not $Locks -or $CliResult -ne 0)) 'Invalid prerequisites or failed CLI propagate; no success continuation'
        Assert ((Test-Path -LiteralPath $marker) -eq ($Stopped -and $Locks)) 'CLI is not invoked before confirmed stop and protected locks'
        if ($Stopped -and $Locks) {
            $call = [IO.File]::ReadAllText($marker)
            Assert ($call.Contains('plugin-import|prepare|--source|repository-review-v1|--recipient|fixture-recipient|--operation-id|' + $ImportOperationId.ToString('D'))) 'CLI receives explicit chosen source, recipient and original operation UUID'
            $admission = [IO.File]::ReadAllText((Join-Path $transaction 'import-admission.json')) | ConvertFrom-Json
            Assert ($admission.applicationStopped -eq $true -and $admission.recipient -eq 'fixture-recipient') 'Addressed admission retains stopped-app and recipient evidence'
        }
        Assert (-not $env:TODOGRAPH_IMPORT_ADMISSION_SECRET) 'Short-lived admission secret is cleared even after failure'
    } finally {
        $env:BOY_SCOUT_UPDATE_SESSION = $priorUpdate; $env:BOY_SCOUT_VERIFY_SESSION = $priorVerify
        $env:BOY_SCOUT_UPDATE_MODE = $priorMode; $env:TODO_GRAPH_DB = $priorDb
    }
}
Run-OwnedImport $false 0 $true
Run-OwnedImport $true 0 $false
Run-OwnedImport $true 1 $true
Run-OwnedImport $true 0 $true
Write-Host "Evidence: $fixture"
$global:LASTEXITCODE = 0
