# TodoGraph favicon

Visible Google Chrome checks the installed site's icon links, HTTP image responses,
and byte-for-byte matches against the SVG and ICO sources. It saves the maximized
application, browser tab, narrow window and 16/32/64px icon previews under
`artifacts/favicon/`. It does not modify application data.

Run from the repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId 'favicon-check-unique-id' -Command 'node tests/FaviconSmoke/browser.mjs'
```

Optional environment variables: `TODOGRAPH_URL` (default `http://127.0.0.1:5207`)
and `PLAYWRIGHT_MODULE` (absolute path to an existing `playwright/index.mjs`).

To regenerate the 32px ICO fallback after editing the SVG, run the same command
with `--write-ico` after `browser.mjs`, then deploy through the standard UI updater.
The generator uses Chrome's SVG rendering and the ICO PNG-frame format, with no
additional dependencies. The existing full-size application logo is unchanged.

Visual review: `artifacts/favicon/ui-concept.png` is the ChatGPT-generated concept,
not an application screenshot. Only its green palette was adopted, using the
existing `$sidebar` and `$accent` colors; page redesign ideas were excluded.
This is a static shell asset; no reusable UI component or agent contract is needed.
Other browsers and installed/PWA home-screen icons are outside this check.
