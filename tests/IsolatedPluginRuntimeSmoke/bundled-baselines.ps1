$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$repository = (Get-Location).Path
$output = Join-Path $repository ('artifacts/bundled-plugin-baselines/' + [Guid]::NewGuid().ToString('N'))
$packages = Join-Path $output 'packages'
$results = [Collections.Generic.List[object]]::new()
. (Join-Path $repository 'scripts/todograph-plugin-installation.ps1')
foreach ($source in Get-ChildItem 'src/Plugins/*/plugin.json') {
    $manifest = [IO.File]::ReadAllText($source.FullName) | ConvertFrom-Json
    & (Join-Path $repository 'scripts/publish-plugins.ps1') -PluginId $manifest.id -Output $packages -Configuration Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $package = Join-Path $packages $manifest.id
    $installed = Join-Path $repository ('artifacts/todo-graph/plugins/' + $manifest.id)
    Assert-TodoGraphPlainPluginPath $installed
    $files = @(Get-TodoGraphPluginFiles $package)
    $differences = [Collections.Generic.List[string]]::new()
    $hashes = [ordered]@{}
    foreach ($file in $files) {
        $relative = $file.Substring($package.Length + 1)
        $actual = Join-Path $installed $relative
        Assert-TodoGraphPlainPluginPath $actual
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
        $hashes[$relative] = $hash
        if (-not (Test-Path -LiteralPath $actual -PathType Leaf) -or (Get-FileHash -LiteralPath $actual -Algorithm SHA256).Hash -cne $hash) { $differences.Add($relative) }
    }
    $results.Add([ordered]@{ id=$manifest.id; version=$manifest.version; package=$package; exactOriginal=($differences.Count -eq 0); differences=@($differences); hashes=$hashes })
}
$result = [ordered]@{ passed=(@($results | Where-Object { -not $_.exactOriginal }).Count -eq 0); installedFilesChanged=$false; packages=@($results) }
[IO.File]::WriteAllText((Join-Path $output 'result.json'), ($result | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
Write-Output "Clean independent build/installed managed-file comparison: $output"
if (-not $result.passed) { throw 'A clean rebuild differs from installed code. Evidence retained; do not register a guessed baseline or modify installed data.' }
