import assert from 'node:assert/strict';
import { readdir, readFile } from 'node:fs/promises';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1.');
const pageFiles = await readdir('src/TodoGraph.WebApp/src/app/pages/settings-page', { recursive: true, withFileTypes: true }).catch(error => {
  if (error.code === 'ENOENT') return [];
  throw error;
});
assert.equal(pageFiles.filter(entry => entry.isFile()).length, 0, 'Retired settings page sources remain.');
for (const path of [
  'src/TodoGraph.WebApp/src/app/app.routes.ts',
  'src/TodoGraph.WebApp/src/app/shared/services/todo-graph-api.service.ts',
  'src/TodoGraph.WebApp/src/app/shared/services/todo-graph-api.service.interface.ts',
  'src/TodoGraph.WebApp/src/app/shared/models/todo-graph.models.ts',
  'src/TodoGraph.Api/TodoGraphModule.cs',
  'src/TodoGraph.Api/Endpoints/TaskMaterialsEndpoints.cs',
  'src/TodoGraph.Api/Materials/MaterialSnapshotStore.cs',
]) {
  const content = await readFile(path, 'utf8');
  assert.doesNotMatch(content, /\bpath:\s*['"]settings['"]|\/settings\/(gitlab|vk|telegram|materials)|(?:GitLabUser|Vk|Telegram)Settings(?:Model|Service)|Map(?:GitLab|Vk|Telegram)SettingsEndpoints|SaveSettingsAsync/, path);
}
const routes = await readFile('src/TodoGraph.WebApp/src/app/app.routes.ts', 'utf8');
assert.match(routes, /path: 'projects\/:projectId\/settings'/, 'Project settings must remain.');
console.log('PASS retired settings sources, client contracts, API mappings and configuration writer removed; project settings preserved.');
