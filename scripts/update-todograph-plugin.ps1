param(
    [ValidateSet('Info', 'Update', 'Status', 'Recover')][string]$Action = 'Info',
    [ValidatePattern('^[a-z][a-z0-9-]{1,63}$')][string]$PluginId,
    [Guid]$OperationId = [Guid]::Empty,
    [ValidatePattern('^[a-zA-Z0-9_.:-]{1,160}$')][string]$SessionId = "local-plugin-update-$([Guid]::NewGuid().ToString('N'))",
    [string]$ExpectedVersion,
    [string]$PreviousPackagePath,
    [string]$PackagePath
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
$Action = @{ info = 'Info'; update = 'Update'; status = 'Status'; recover = 'Recover' }[$Action.ToLowerInvariant()]
if ($Action -ne 'Info' -and -not $PluginId) { throw 'PluginId is required.' }
if ($Action -in @('Status', 'Recover') -and $OperationId -eq [Guid]::Empty) { throw 'Use the exact original OperationId.' }
if ($Action -eq 'Update') {
    if (-not $PackagePath -or -not $PreviousPackagePath -or -not $ExpectedVersion) { throw 'Update requires explicit PackagePath, PreviousPackagePath and ExpectedVersion.' }
    $version = $null
    if (-not [Version]::TryParse($ExpectedVersion, [ref]$version)) { throw 'ExpectedVersion is invalid.' }
    if ($OperationId -eq [Guid]::Empty) { $OperationId = [Guid]::NewGuid() }
} elseif ($PackagePath -or $PreviousPackagePath -or $ExpectedVersion) { throw 'Package/version parameters apply only to Update.' }
if ($Action -in @('Update', 'Recover') -and ($env:BOY_SCOUT_VERIFY_SESSION -or $env:BOY_SCOUT_UPDATE_SESSION -or $env:BOY_SCOUT_PLUGIN_UPDATE_SESSION)) {
    throw 'Start the scoped command outside verify/update/plugin wrappers. Host owns deployment admission; never nest wrappers around this command.'
}
foreach ($name in @('PackagePath', 'PreviousPackagePath')) {
    $value = Get-Variable -Name $name -ValueOnly
    if ($value) {
        $value = [IO.Path]::GetFullPath($value)
        if ($value.Contains('"') -or $value.Contains("`r") -or $value.Contains("`n")) { throw 'Invalid package path.' }
        Set-Variable -Name $name -Value $value
    }
}
. (Join-Path $PSScriptRoot 'todograph-administrator.ps1')
$elevation = @("-Action $Action", "-SessionId `"$SessionId`"")
if ($PluginId) { $elevation += "-PluginId $PluginId" }
if ($OperationId -ne [Guid]::Empty) { $elevation += "-OperationId $OperationId" }
if ($Action -eq 'Update') {
    $elevation += "-ExpectedVersion `"$ExpectedVersion`""
    $elevation += "-PreviousPackagePath `"$PreviousPackagePath`""
    $elevation += "-PackagePath `"$PackagePath`""
    Write-Host "Plugin '$PluginId' operation $OperationId. Keep this ID for Status/Recover; no automatic repeat."
}
Invoke-TodoGraphAdministrator -ScriptPath $PSCommandPath -ScriptArguments $elevation
$repository = Split-Path -Parent $PSScriptRoot
$api = Join-Path $repository 'artifacts/todo-graph/TodoGraph.Api.dll'
if (-not (Test-Path -LiteralPath $api -PathType Leaf)) { throw 'Published AppHost is missing; perform the standard host update first.' }
$hostAssembly = Join-Path $repository 'artifacts/todo-graph/TodoGraph.Plugins.Host.dll'
foreach ($file in @($api, $hostAssembly)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf) -or -not [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($file)).Contains('PluginMaintenanceClient')) {
        throw 'Published host does not support the client-only maintenance mode. Perform the standard host update; the old server entrypoint was not executed.'
    }
}
$client = @('plugin-maintenance', '--action', $Action, '--session-id', $SessionId)
if ($PluginId) { $client += @('--plugin-id', $PluginId) }
if ($OperationId -ne [Guid]::Empty) { $client += @('--operation-id', $OperationId.ToString('D')) }
if ($Action -eq 'Update') { $client += @('--expected-version', $ExpectedVersion, '--previous-package', $PreviousPackagePath, '--package', $PackagePath) }
& dotnet $api @client
exit $LASTEXITCODE
