# ToolWorkSmoke

Run from the repository root through the shared verification lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session>' -Command 'dotnet run --project tests/ToolWorkSmoke'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session>' -Command 'dotnet run --project tests/ToolWorkSmoke -- --native'
```

The deterministic SQLite suite checks role/task/edition scope, mandatory contiguous reading, exact output grants, idempotence, operation sequence, real existing workflow approvals, out-of-band revisions, Stop, no silent migration and canonical analyst source instructions. It does not claim model compliance from string assertions.

The native operational check runs an isolated HTTP host and the existing run worker against **real registered OpenCode sessions, real MCP tools and a real model**. A current binding and a resolved historical handoff are separate artifacts; the coordinator must select only the current binding. Executor publishes the exact assigned result, coordinator reads it and the same ProcessRun completes through tools. No context/document-edition inputs, extra handoff documents or final-result JSON interpretation are permitted. It checks audit links/receipts and captures transcripts plus payload metrics.

After local publication, compare against the exact published Release assemblies:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session>' -Command 'dotnet run --configuration Release --project tests/ToolWorkSmoke -- --native --installed-api artifacts/todo-graph'
```

Artifacts are saved under `artifacts/tool-work/checks-<uuid>` or `native-<uuid>`. Native fixtures create their own SQLite files/project/task and registered chats; they do not alter production tasks, permissions or repositories. Their sessions end with tool access revoked. Actual tool payload metrics are not a measurement of full token/cost or elapsed-time savings.

Not covered by this slice: code/runtime/Git tools, images, UI start-mode selector, existing-task/definition migration, automatic infrastructure recovery. Existing protocol regressions use `ITR155DocumentContextSmoke` and `OpenSpecHandoffSmoke`; these verify continued compatibility, not removal of historical legacy-protocol problems.
