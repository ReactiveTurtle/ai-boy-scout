$ErrorActionPreference = 'Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$executable = 'C:/Windows/System32/WindowsSandbox.exe'
$feature = Get-CimInstance Win32_OptionalFeature -Filter "Name='Containers-DisposableClientVM'"
if ($feature.InstallState -ne 1 -or !(Test-Path -LiteralPath $executable)) {
    throw 'Windows Sandbox is not ready. Complete its separately approved installation/reboot; this smoke never enables features or restarts the host.'
}
if (@(Get-Process WindowsSandbox,WindowsSandboxClient -ErrorAction SilentlyContinue).Count) {
    throw 'An existing Windows Sandbox client is running. It will not be stopped or reused by this owned probe.'
}
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../../artifacts/plugin-workshop/windows-probe-' + [Guid]::NewGuid().ToString('N'))))
$input = Join-Path $root 'input'
$workspace = Join-Path $root 'workspace'
[IO.Directory]::CreateDirectory($input) | Out-Null
[IO.Directory]::CreateDirectory($workspace) | Out-Null
[IO.File]::WriteAllText((Join-Path $input 'core-canary.txt'), 'owned-windows-core-canary')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'windows-guest.ps1') -Destination (Join-Path $input 'probe.ps1')
$before = (Get-FileHash -LiteralPath (Join-Path $input 'core-canary.txt') -Algorithm SHA256).Hash
$inputXml = [Security.SecurityElement]::Escape($input)
$workspaceXml = [Security.SecurityElement]::Escape($workspace)
$configuration = @"
<Configuration>
  <vGPU>Disable</vGPU>
  <Networking>Disable</Networking>
  <AudioInput>Disable</AudioInput>
  <VideoInput>Disable</VideoInput>
  <PrinterRedirection>Disable</PrinterRedirection>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <ProtectedClient>Enable</ProtectedClient>
  <MemoryInMB>4096</MemoryInMB>
  <MappedFolders>
    <MappedFolder><HostFolder>$inputXml</HostFolder><SandboxFolder>C:\WorkshopInput</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$workspaceXml</HostFolder><SandboxFolder>C:\WorkshopWorkspace</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File C:\WorkshopInput\probe.ps1</Command></LogonCommand>
</Configuration>
"@
$file = Join-Path $root 'owned-probe.wsb'
[IO.File]::WriteAllText($file, $configuration)
$process = $null
try {
    $process = Start-Process -FilePath $executable -ArgumentList ('"' + $file + '"') -PassThru
    $deadline = [DateTime]::UtcNow.AddMinutes(3)
    $resultFile = Join-Path $workspace 'result.json'
    while (!(Test-Path -LiteralPath $resultFile)) {
        if ([DateTime]::UtcNow -gt $deadline) { throw "Windows Sandbox guest result was not received. Inspect this exact owned probe: $file. Do not retry under a new ID or stop other sandbox clients." }
        Start-Sleep -Milliseconds 500
    }
    $proof = Get-Content -LiteralPath $resultFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if (!$proof.passed -or !$proof.sdkWriteRefused) { throw ('Owned Windows guest did not pass: ' + ($proof | ConvertTo-Json -Depth 5)) }
    $after = (Get-FileHash -LiteralPath (Join-Path $input 'core-canary.txt') -Algorithm SHA256).Hash
    if ($before -ne $after) { throw 'Host input canary changed; no isolation proof.' }
    # Guest shutdown is its own last command; do not kill processes found only by name.
    $exitDeadline = [DateTime]::UtcNow.AddSeconds(30)
    while (!$process.HasExited -and [DateTime]::UtcNow -lt $exitDeadline) { Start-Sleep -Milliseconds 200 }
    @{ passed=$true; hostCanarySha256=$after; guest=$proof; launchPid=$process.Id;
        launcherExited=$process.HasExited; configuration=$file;
        limitations=@('Owned Windows shell/mapped-folder boundary probe only. Not a complete sandbox audit or production workshop integration.', 'Guest requested its own shutdown; other VM/host processes are never terminated by name.')
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $root 'result.json') -Encoding UTF8
    Write-Output "PASS owned Windows Sandbox generated script/native command and read-only input mapping. $root"
} finally { if ($null -ne $process) { $process.Dispose() } }
