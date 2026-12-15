# Addressed read-only failure cleanup

Focused executable smoke uses the actual SessionManagement DI service and SQLite
chat registry against its own loopback Kestrel native-protocol fixture. No live
provider, paid model, user database, plugins, host API or registration files.

From repository root, parent verifier runs:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session-id>' -Command 'dotnet run --project tests/ReadOnlyChatCleanupSmoke/ReadOnlyChatCleanupSmoke.csproj'
```

Coverage: default false, uncertain sole POST, failed beforeSubmit, caller
cancellation during actual sent POST/after exact queue read, timeout recovering
existing input without resubmission, first-read model failure, completed answer,
partial read refusing ownership, awaited held interrupt response and 15-second
independent cleanup budget, sanitized cleanup failure preserving the original
exception object, invalid/unregistered/moved/foreign context and native tools,
changed cleanup prerequisites, exact model/variant 256/128 and rejected 257/129.
All HTTP mutations are fixture-owned; unexpected routes/IDs fail. Each case asserts
one originally created chat, at most one registered connection/prompt/interrupt.

Evidence is written to `artifacts/readonly-chat-cleanup/<run-id>/result.json` and
one own SQLite registry per case. The focused test does not claim live-provider
interruption, client-MCP bridge integration or deployment verification. Existing
GitLab review tool smoke remains the bridge/permission regression check.
