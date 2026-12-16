param([string]$Output = ('artifacts/retirement-startup-binaries/' + [guid]::NewGuid().ToString('N')))
$ErrorActionPreference='Stop'
if(!$env:BOY_SCOUT_VERIFY_SESSION){throw 'Use invoke-verify.ps1.'}
$root=[IO.Path]::GetFullPath($Output)
if(Test-Path -LiteralPath $root){throw 'Choose a new owned fixture output.'}
foreach($case in @(
    @{Folder='v1';Id='isolated-proof';Version='1.0.0'},
    @{Folder='v2';Id='isolated-proof';Version='1.1.0'},
    @{Folder='legacy';Id='legacy-proof';Version='1.0.0'},
    @{Folder='replacement-proof';Id='replacement-proof';Version='1.0.0'},
    @{Folder='direct-proof';Id='direct-proof';Version='1.0.0'},
    @{Folder='transitive-proof';Id='transitive-proof';Version='1.0.0'}
)){
    dotnet publish tests/IsolatedPluginRuntimeSmoke/Fixture/RuntimeFixture.csproj -c Release "-p:FixtureVersion=$($case.Version)" "-p:FixturePluginId=$($case.Id)" -p:ExportHostService=false -p:UnsafeBinding=false -p:GuardExport= -p:LaunchExport= -p:MutationGuardExport= -o (Join-Path $root $case.Folder)
    if($LASTEXITCODE){exit $LASTEXITCODE}
}
dotnet run --project tests/IsolatedPluginRuntimeSmoke -c Release -- --retirement-startup $root
exit $LASTEXITCODE
