param([string]$Image = 'public.ecr.aws/docker/library/node:24.18.0-trixie-slim')
$ErrorActionPreference = 'Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
# Owned disposable data only. No user plugin, repo/core directory or host credentials are mounted.
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../../artifacts/plugin-workshop/dev-environment-' + [Guid]::NewGuid().ToString('N'))))
$workspace = Join-Path $root 'workspace'
$sdk = Join-Path $root 'readonly-sdk'
[IO.Directory]::CreateDirectory($workspace) | Out-Null
[IO.Directory]::CreateDirectory($sdk) | Out-Null
[IO.File]::WriteAllText((Join-Path $sdk 'core-canary.txt'), 'owned-core-canary-unchanged')
$before = (Get-FileHash -LiteralPath (Join-Path $sdk 'core-canary.txt') -Algorithm SHA256).Hash
$fixture = Join-Path $PSScriptRoot 'fixture'
Copy-Item -LiteralPath (Join-Path $fixture 'package.json') -Destination $workspace
Copy-Item -LiteralPath (Join-Path $fixture 'prepare.mjs') -Destination $workspace
Copy-Item -LiteralPath (Join-Path $fixture 'development.test.mjs') -Destination $workspace
$imageId = (& docker image inspect --format '{{.Id}}' $Image)
if ($LASTEXITCODE -ne 0 -or $imageId -notmatch '^sha256:[a-f0-9]{64}$') { throw 'The explicitly selected local image is required; no pull or fallback image is allowed.' }
$container = 'tg-workshop-dev-spike-' + [Guid]::NewGuid().ToString('N')
try {
    $args = @('run', '--detach', '--pull=never', '--name', $container, '--network', 'none', '--read-only',
        '--user', '1000:1000', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges', '--pids-limit', '64',
        '--memory', '512m', '--cpus', '1', '--tmpfs', '/tmp:rw,noexec,nosuid,size=64m',
        '--mount', "type=bind,source=$workspace,target=/work", '--mount', "type=bind,source=$sdk,target=/sdk,readonly",
        '--env', 'HOME=/tmp', '--env', 'npm_config_cache=/tmp/npm-cache', '--env', 'npm_config_update_notifier=false',
        '--workdir', '/work', $imageId, 'sh', '-c', 'node prepare.mjs && npm test')
    & docker @args
    if ($LASTEXITCODE -ne 0) { throw 'Owned development container failed to start.' }
    $inspection = (& docker inspect $container | ConvertFrom-Json)[0]
    $mounts = @($inspection.Mounts)
    if ($inspection.Config.User -ne '1000:1000' -or $inspection.HostConfig.NetworkMode -ne 'none' -or
        !$inspection.HostConfig.ReadonlyRootfs -or $inspection.HostConfig.Privileged -or
        'ALL' -notin @($inspection.HostConfig.CapDrop) -or $mounts.Count -ne 2 -or
        @($mounts | Where-Object { $_.Type -ne 'bind' -or $_.Destination -notin @('/work','/sdk') }).Count -ne 0 -or
        !($mounts | Where-Object Destination -EQ '/work').RW -or ($mounts | Where-Object Destination -EQ '/sdk').RW) {
        throw 'Actual Docker isolation/mount metadata does not match the owned policy.'
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        $running = & docker inspect --format '{{.State.Running}}' $container
        if ($LASTEXITCODE -ne 0) { throw 'Owned container state is unknown.' }
        if ($running -ne 'true') { break }
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Owned spike exceeded its deadline.' }
        Start-Sleep -Milliseconds 200
    } while ($true)
    $logs = & docker logs $container 2>&1
    [IO.File]::WriteAllText((Join-Path $root 'container.log'), ($logs -join "`n"))
    $logs | Write-Output
    $exitCode = & docker inspect --format '{{.State.ExitCode}}' $container
    if ($LASTEXITCODE -ne 0 -or $exitCode -ne '0') { throw 'Normal command/script/test or isolation assertion failed.' }
    $after = (Get-FileHash -LiteralPath (Join-Path $sdk 'core-canary.txt') -Algorithm SHA256).Hash
    if ($after -ne $before) { throw 'Read-only canary changed; no isolation proof.' }
    $proof = Get-Content -LiteralPath (Join-Path $workspace 'proof.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if (!$proof.npmScript -or !$proof.sdkWriteRefused -or !$proof.noHostFilesystem -or !$proof.noDockerSocket -or !$proof.noExternalNetwork) { throw 'Incomplete owned proof.' }
    @{ passed=$true; image=$Image; imageId=$imageId; sourceScope='owned fixture only'; coreCanarySha256=$after; proof=$proof;
        mounts=@($mounts | Select-Object Type,Destination,RW); network=$inspection.HostConfig.NetworkMode;
        limitations=@('Linux Node/npm only; not Windows/.NET SDK/native/rebase/browser proof.', 'No network: dependency download/restore is not provided or tested.', 'No SessionManagement or workshop tool integration, permission change, source synchronization or production execution.')
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $root 'result.json') -Encoding UTF8
    Write-Output "PASS owned development environment boundary: ordinary shell/script/npm tests and source writes, SDK read-only, no host files/socket/network. $root"
} finally {
    & docker rm -f $container 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Cleanup of owned container $container was not confirmed." }
}
