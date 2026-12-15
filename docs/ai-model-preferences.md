# Browser AI model preferences

> Legacy compatibility contract. Project defaults and durable plugin case overrides
> now use [project-ai-profiles.md](project-ai-profiles.md). The helper below remains
> for preserving previous browser choices and the separate global host workshop;
> it is not the shared server-side project baseline. Reading a legacy entry must not
> silently migrate/write it or start AI. The development chat UI is now connected
> through the durable picker; the historical "future chat" note below is superseded.

`src/ui/ai-model-preferences.ts` is shared by the Angular worktree remarks UI and the Lit commit plugin. It stores model IDs **including provider** and reasoning variants in localStorage, not secrets, pending payloads, or permissions. No extra dependency is needed for these small native storage operations.

## Scope and inheritance

- Purposes are independent: `commit`, `remarks`, `chat`; additional plugins use `plugin:<stable-plugin-id>:<purpose>`.
- `readAiModelPreference(purpose, projectId, directory)` prefers the worktree's entry and otherwise uses the last selection in that project for that purpose.
- `saveAiModelPreference(purpose, projectId, directory, { model, variant })` updates that worktree's preference and the project's last choice. Existing choices in other worktrees are unchanged. With an empty directory, only the project default is updated.
- Forward/back slashes and trailing separators are normalized in the directory key. No cross-project or cross-purpose fallback. No account/device sync.
- Explicitly selecting the empty model is remembered, including at worktree scope; it does not restore a project default on the next load.
- Invalid entries are ignored; unavailable storage is tolerated. Manual selection remains usable without persistence.

## Integration contract (including the future worktree chat)

1. On project/worktree address change, read the relevant purpose. On catalog arrival/retry, reconcile it with `availableAiModelPreference(saved, models)`.
2. Apply only a model that exists in the current catalog. An absent model produces an empty selection; do not choose a replacement automatically. An unavailable variant falls back to the model's default mode. Do not overwrite the stored choice merely because a catalog request failed or a model is temporarily unavailable.
3. On explicit model change, clear the old variant and save the pair. On variant change, save the pair again. Restore values in the rendered select options as well as the view model (options can arrive asynchronously).
4. Never start a chat, AI request, job or commit when restoring preferences. Never modify a durable pending request: recovery replays its original model/variant/request ID, independently of current UI preferences.
5. Future worktree chat uses purpose `chat`; it is **not connected yet** because that chat UI is absent. Existing native sessions may have their own actual model; these defaults must not silently override an active session's profile.

Agent contracts/permissions are unchanged: these are human UI defaults, not an agent command or model-switch API. New UI implementers should use this contract rather than introduce a separate preferences store.
