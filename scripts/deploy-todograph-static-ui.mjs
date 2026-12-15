import { copyFileSync, cpSync, existsSync, readdirSync, renameSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

if (!process.env.BOY_SCOUT_UPDATE_SESSION || !process.env.BOY_SCOUT_VERIFY_SESSION) {
  throw new Error('Run npm.cmd run deploy:todo-graph-ui; it acquires the update and build/test locks.');
}

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const source = join(root, 'src', 'TodoGraph.Api', 'wwwroot');
const target = join(root, 'artifacts', 'todo-graph', 'wwwroot');
if (!existsSync(join(source, 'index.html')) || !existsSync(join(target, 'index.html')) ||
    !existsSync(join(root, 'artifacts', 'todo-graph', 'TodoGraph.Api.dll'))) {
  throw new Error('Build the UI and verify the existing published TodoGraph host before updating static assets.');
}
// Host UI publication never edits plugin assets. They are managed package files,
// covered by original baselines and the same scoped lifecycle as the backend DLL.
// Keep older hashed assets for open tabs. Switch index only after every new asset is available.
for (const entry of readdirSync(source, { withFileTypes: true })) {
  if (entry.name !== 'index.html') cpSync(join(source, entry.name), join(target, entry.name), { recursive: true });
}
const stagedIndex = join(target, `.index-${process.pid}.tmp`);
copyFileSync(join(source, 'index.html'), stagedIndex);
renameSync(stagedIndex, join(target, 'index.html'));
console.log('Deployed TodoGraph host static UI only; all plugin files/baselines/settings and active API/model sessions unchanged.');
