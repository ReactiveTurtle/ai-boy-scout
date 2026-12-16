param([Parameter(Mandatory=$true)][string]$BootstrapScript)
$ErrorActionPreference='Stop'
if(!$env:BOY_SCOUT_VERIFY_SESSION){throw 'Use invoke-verify.ps1.'}
$path=[IO.Path]::GetFullPath($BootstrapScript)
$tokens=$null; $errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Invalid bootstrap syntax.'}
$definition=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'GetJson'},$true)
if(!$definition){throw 'Missing exact bootstrap reader.'}
# Only this trusted local function definition is loaded. The administrative workflow is never executed.
. ([scriptblock]::Create($definition.Extent.Text))
function Invoke-RestMethod { param($Uri,$TimeoutSec,$ErrorAction) Write-Output -NoEnumerate $script:reply }
$base='http://owned-fixture.invalid'
foreach($count in @(0,1,2)){
    $script:reply=@(for($i=0;$i -lt $count;$i++){[pscustomobject]@{operationId="own-$i";revision=3;recovery=$null}})
    $rows=@(GetJson '/read-only-fixture')
    if($rows.Count -ne $count){throw "Top-level array count changed: expected$count got$($rows.Count)."}
    for($i=0;$i -lt $count;$i++){
        $row=@($rows|Where-Object operationId -eq "own-$i")
        if($row.Count -ne 1 -or $row[0].revision -ne 3 -or $row[0].recovery){throw 'Exact receipt falsely changed through response nesting.'}
    }
}
$script:reply=[pscustomobject]@{plugins=@([pscustomobject]@{id='own-plugin';configuredEnabled=$true})}
if((GetJson '/catalog-fixture').plugins.Count -ne 1){throw 'Nested catalog arrays were incorrectly flattened.'}
Write-Host 'PASS actual bootstrap reader / zero-one-two top-level JSON items / exact receipt / nested catalog preserved / no network or production side effects'
