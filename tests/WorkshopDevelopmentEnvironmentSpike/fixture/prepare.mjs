import { writeFile } from 'node:fs/promises';
// An ordinary source-owned script, not a host compiler whitelist.
await writeFile('generated.mjs', 'export const value = 42;\n');
