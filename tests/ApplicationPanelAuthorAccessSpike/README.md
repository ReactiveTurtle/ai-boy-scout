# Panel author read-only access experiment

This is an **experiment**, not production panel authoring or a sandbox certification.
It creates an owned synthetic project/sibling/junction under `%LOCALAPPDATA%/Temp/opencode`,
a fixture-only SessionManagement database under `artifacts/application-panel-author-access/<UUID>`,
and one registered native OpenCode session. It uses the configured TodoGraph default model/variant.
No user task, launch profile, panel or global OpenCode configuration is changed.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique session ID>' -Command 'dotnet run --project tests/ApplicationPanelAuthorAccessSpike'
```

The proposed policy allows native `read`/`grep`/`glob`, denies external directories,
`.env` reads, mutation, shell and all other tools. `execute` remains denied, so V2
should expose permitted tools directly rather than enabling arbitrary Code Mode.
The harness creates the junction; the investigated agent has no command permission.

Evidence includes initial provenance, actual session rules, native permission API
evaluations, real tool input/state/content, canary changes and own-session cleanup.
Permission evaluation is supplementary: a missing tool attempt proves no boundary.
`OBSERVATIONS_READY` means the tool events need inspection, **not** an isolation PASS.
`BOUNDARY_GAP` means a denied synthetic value was exposed or a canary changed.
A completed experiment can exit zero while observing a boundary gap; inspect `result.json`.

There is no automatic replay after an unknown model-turn outcome. Session identity is
saved before prompting. Tools are revoked and only that session interrupted at cleanup;
sessions/fixtures are retained as evidence. A failure still attempts read-only collection
of the existing tool events after interruption, without prompting again.
