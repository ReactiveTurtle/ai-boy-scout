param()

$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) {
    throw 'Run this check through scripts/invoke-verify.ps1 with your SessionId.'
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$config = Get-Content (Join-Path $repositoryRoot 'opencode.jsonc') -Raw | ConvertFrom-Json
$expectedModel = 'openai/gpt-image-2'
$model = $config.providers.openai.models.'gpt-image-2'
if ($model.type -ne 'image' -or $model.disabled -ne $false -or
    $model.package -ne '@opencode/ai/providers/openai/images' -or
    $model.capabilities.input -notcontains 'image' -or
    $model.capabilities.output -notcontains 'image' -or
    $config.experimental.image_generate.model -ne $expectedModel) {
    throw 'The project must explicitly enable the ChatGPT image model and select its Images runtime.'
}

foreach ($resource in @($expectedModel, 'opencode/grok-imagine-image-2.0', 'other/image-model')) {
    $effect = $null
    foreach ($rule in $config.permissions) {
        if ($rule.action -eq 'experimental_image_generate' -and $resource -like $rule.resource) {
            $effect = $rule.effect
        }
    }
    $expectedEffect = if ($resource -eq $expectedModel) { 'allow' } else { 'deny' }
    if ($effect -ne $expectedEffect) {
        throw "Unexpected image generation permission for ${resource}: $effect"
    }
}

$location = [Uri]::EscapeDataString($repositoryRoot)
$providerJson = opencode api get "/api/provider/openai?location[directory]=$location"
if ($LASTEXITCODE -ne 0) { throw 'OpenCode provider inspection failed.' }
$provider = ($providerJson | ConvertFrom-Json).data
if ($provider.settings.baseURL -ne 'https://chatgpt.com/backend-api/codex') {
    throw 'The active OpenAI provider is not using the expected ChatGPT/Codex endpoint.'
}

$modelsJson = opencode api get "/api/model?location[directory]=$location&types=image"
if ($LASTEXITCODE -ne 0) { throw 'OpenCode image model inspection failed.' }
$available = @(($modelsJson | ConvertFrom-Json).data | Where-Object {
    $_.providerID -eq 'openai' -and $_.id -eq 'gpt-image-2' -and $_.enabled
})
if ($available.Count -ne 1 -or $available[0].capabilities.input -notcontains 'image' -or
    $available[0].package -ne '@opencode/ai/providers/openai/images') {
    throw 'The ChatGPT image model is not available with image editing support in the live OpenCode server.'
}

Write-Host 'PASS: ChatGPT image model and editing support are available; other image generators are denied.'
Write-Host 'This configuration check does not submit an image generation request.'
