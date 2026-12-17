import { readFile } from 'node:fs/promises';
import { transformWithEsbuild } from 'vite';
const file = new URL('../src/tui.tsx', import.meta.url);
await transformWithEsbuild(await readFile(file, 'utf8'), file.pathname, { loader: 'tsx', jsx: 'preserve' });
console.log('PASS TUI TSX parsing (not a live renderer or installed UI check)');
