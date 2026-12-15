# Worktree preference and action checks

From `D:\Projects\boy-scout`, against the updated installed application:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId worktree-preferences-manual-<unique-suffix> -Command 'node tests/WorktreePreferencesSmoke/models.mjs; if ($LASTEXITCODE -eq 0) { node tests/WorktreePreferencesSmoke/filters.mjs }; if ($LASTEXITCODE -eq 0) { node tests/WorktreePreferencesSmoke/ai-browser.mjs }; if ($LASTEXITCODE -eq 0) { node tests/WorktreePreferencesSmoke/layout.mjs }'
```

- `models.mjs`: shared storage unit tests, including reserved future-chat purpose (not a chat UI test).
- `filters.mjs`: installed filter/search/sort reload/reopen, resets, storage failures. Uses a fresh browser context; if only one project exists, a second explicitly synthetic project ID reuses the real project's read-only inventory for isolation testing.
- `ai-browser.mjs`: installed Lit commit and Angular remarks selectors with real catalog/two existing worktrees; project inheritance, worktree independence, address switch, reload and temporary missing-model fixture. Requires two models with reasoning variants. No model inference calls or Git mutations.
- `layout.mjs`: installed creation action geometry, typography, wide/narrow physical windows, 125% text size and a long Russian label fixture; opens/closes the existing dialog without creating a worktree.
- `loading.mjs`: holds real detailed inventory responses and verifies a visual preloader with no partial cards/counts/empty states; captures first-painted sorted/filtered rows, stable refresh, reduced motion and error/retry/empty transitions. Repeat with `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId worktree-loading-manual-<unique-suffix> -Command 'node tests/WorktreePreferencesSmoke/loading.mjs'`.

Browser checks use visible maximized Google Chrome and `viewport: null`; only the layout check subsequently narrows the physical window. `PLAYWRIGHT_MODULE` may point to a local Playwright ESM entry. `TODOGRAPH_URL` defaults to `http://127.0.0.1:5207`. Fresh browser contexts keep real user preferences untouched. Evidence is written to `artifacts/worktree-preferences/`.
