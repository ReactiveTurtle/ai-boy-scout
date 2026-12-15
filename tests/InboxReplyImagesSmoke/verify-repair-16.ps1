$ErrorActionPreference = 'Stop'
if ($env:BOY_SCOUT_VERIFY_SESSION -notmatch '^recovery-16-\d+$') {
    throw 'The exact TodoGraph host repair checker must run via invoke-verify for work #16.'
}

Push-Location (Join-Path $PSScriptRoot '..\..')
try {
    & dotnet run --configuration Release --project tests/ITR136TelegramRepliesSmoke
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & npm.cmd run build:todo-graph
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & node tests/InboxReplyImagesSmoke/browser.mjs "$env:USERPROFILE/.config/opencode/node_modules/playwright" --wide-only
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Output 'Neutral PNG: persistence, current web question, task gallery, mocked Telegram payload, buttons and answer passed.'
    Write-Output 'PARTIAL: this smoke does not cover lookup of original question history, outgoing attachments on native OpenCode questions and ordinary replies, live answer buttons, or attaching an image to an existing system-wait request.'
    # This version verifies only part A. Exit 2 deliberately prevents the host from marking the entire work Verified.
    exit 2
}
finally { Pop-Location }
