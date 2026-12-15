$ErrorActionPreference = 'Stop'
$resolve = Join-Path $PSScriptRoot '../../.agent-work/tasks/separate-application-services/launch-draft/Resolve-StandComposition.ps1'

function AssertRejected([string[]]$Components, [string]$Message) {
    try { $null = & $resolve -Components $Components }
    catch {
        if ($_.Exception.Message -like "*$Message*") { return }
        throw
    }
    throw "Expected rejection for $($Components -join ', '): $Message"
}

$names = @('ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi')
for ($mask = 1; $mask -lt 16; $mask++) {
    $chosen = @(for ($i = 0; $i -lt $names.Count; $i++) {
        if ($mask -band (1 -shl $i)) { $names[$i] }
    })
    if (($mask -band 2) -and -not ($mask -band 1)) {
        AssertRejected $chosen 'ExtranetWeb requires ExtranetApi'
        continue
    }
    $plan = & $resolve -Components $chosen
    if (($plan.Components -join ',') -cne ($chosen -join ',') -or $plan.UseNginx -ne [bool]($mask -band 2)) {
        throw "Unexpected plan for $($chosen -join ', '): $($plan | ConvertTo-Json -Compress)"
    }
}
AssertRejected @() 'Select at least one component'
AssertRejected @('ExtranetApi', 'nginx') 'Unknown Service Management component'
AssertRejected @('InternalApi', 'internalapi') 'Select each component only once'
$pair = & $resolve -Components @('extranetweb', 'ExtranetApi')
if (($pair.Components -join ',') -cne 'ExtranetApi,ExtranetWeb') { throw 'Expected canonical names and API-first order.' }
Write-Host 'PASS: all 15 nonempty subsets, explicit missing ExtranetApi, no extra APIs, nginx only with ExtranetWeb, malformed selections rejected.'
