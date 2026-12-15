# Material Symbols Rounded

Official Google Material Symbols Rounded variable font, distributed unchanged under Apache-2.0. License: `LICENSE-material-symbols.txt` (copied from the same revision).

- Upstream: https://github.com/google/material-design-icons
- Revision: `10ecc14790612ca8fd164e3f4ffe9c16fc50d5b7` (2026-10-23).
- Original: `variablefont/MaterialSymbolsRounded[FILL,GRAD,opsz,wght].woff2`.
- Download: https://raw.githubusercontent.com/google/material-design-icons/10ecc14790612ca8fd164e3f4ffe9c16fc50d5b7/variablefont/MaterialSymbolsRounded%5BFILL%2CGRAD%2Copsz%2Cwght%5D.woff2
- Local: `material-symbols-rounded-10ecc147.woff2` (5,402,952 bytes).
- SHA-256: `3a0c75876e6e161f9afc145472130c25f5490c9434c0d5217d8745d155aa6183`.
- Upstream Git blob SHA-1: `1a587488d5acd834f15d637591bcc5cffd8bd73b`.

`src/styles.scss` defines the local font face. The existing `app-icon` component supplies icon ligatures/styles. No Google Fonts request or npm font package is required at build time or runtime. The complete font is intentionally retained so new icons do not silently disappear from a subset.

When updating, review the upstream revision/license, keep an immutable versioned filename, update these hashes and the regression check, and verify actual glyph rendering with external browser requests blocked. Do not silently replace a file under the old versioned URL.
