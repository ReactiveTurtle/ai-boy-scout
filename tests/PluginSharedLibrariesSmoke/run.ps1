$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/plugin-shared-libraries/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
dotnet publish tests/PluginSharedLibrariesSmoke/Fixture/SharedFixture.csproj -c Release -o (Join-Path $root 'shared')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish tests/PluginSharedLibrariesSmoke/Plain/PlainFixture.csproj -c Release -o (Join-Path $root 'plain')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$variants = Join-Path $root 'variants'
$key = Join-Path $root 'owned-test-key.snk'
$rsa = [Security.Cryptography.RSACryptoServiceProvider]::new(2048)
$rsa.PersistKeyInCsp = $false
try { [IO.File]::WriteAllBytes($key, $rsa.ExportCspBlob($true)) } finally { $rsa.Dispose() }
foreach ($variant in @(
    @{ Name='forward'; Version='3.4.6'; Extra=@() },
    @{ Name='backward'; Version='3.4.4'; Extra=@() },
    @{ Name='minor'; Version='3.5.0'; Extra=@() },
    @{ Name='major'; Version='4.0.0'; Extra=@() },
    @{ Name='culture'; Version='3.4.6'; Extra=@('-p:FixtureCulture=fr') },
    @{ Name='signed'; Version='3.4.6'; Extra=@('-p:SignAssembly=true', "-p:AssemblyOriginatorKeyFile=$key") }
)) {
    $extra = $variant.Extra
    dotnet publish tests/PluginSharedLibrariesSmoke/Unlisted/Owned.Unlisted.csproj -c Release -o (Join-Path $variants $variant.Name) "-p:Version=$($variant.Version)" "-p:AssemblyVersion=$($variant.Version).0" "-p:InformationalVersion=$($variant.Version)" @extra
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
dotnet run --project tests/PluginSharedLibrariesSmoke/PluginSharedLibrariesSmoke.csproj -c Release -- (Join-Path $root 'shared') (Join-Path $root 'plain') (Join-Path $root 'scenario') $variants
exit $LASTEXITCODE
