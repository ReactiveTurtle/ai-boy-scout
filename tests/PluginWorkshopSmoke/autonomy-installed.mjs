import { readFile, mkdir, stat, writeFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
// Read-only installed check. Never create a user chat, submit a paid model prompt, or answer permissions.
const base = 'http://127.0.0.1:5207';
const assembly = resolve('artifacts/todo-graph/TodoGraph.Module.dll');
const bytes = await readFile(assembly);
const markers = ['pluginAutonomy', 'Prefer autonomous plugins', 'Own worker shutdown',
  'Autonomy never bypasses SessionManagement', 'original pinned guidance', 'runtimeMode: startup (default) or isolated-v1', 'src/ui/_code-syntax.scss',
  'exports supports ["assignment-guard", "application-launch-engine", "development-chat-feature", "application-launch-provider"]', 'holds a generation lease', 'including assignment-guard exports', 'A live handle blocks engine reload',
  'No Sessions.Transport or arbitrary root service',
  'Host/API publication and host static UI deployment do not build or replace installed plugin files',
  'Plugin JS/UI is managed package code too', 'not workshop tools',
  'backend startup/root-DI loading has been removed', 'six collected generations', 'fixed framework System.Text.Json'];
for (const marker of markers) {
  if (!bytes.includes(Buffer.from(marker, 'utf16le'))) throw new Error(`Published module lacks autonomy instruction: ${marker}`);
}
const pluginHost = resolve('artifacts/todo-graph/TodoGraph.Plugins.Host.dll');
const hostBytes = await readFile(pluginHost);
for (const marker of ['PluginUpdateStartupFence', 'ReloadTransactionAsync', 'AbandonBeforePublication', 'PluginMaintenanceServer', 'PluginMaintenanceClient', 'WorkspaceQueueLease', 'IsolatedAssignmentGuard', 'IsolatedGuardOutcome']) {
  if (!hostBytes.includes(Buffer.from(marker, 'utf8'))) throw new Error(`Published plugin host lacks durable runtime support: ${marker}`);
}
async function json(path) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) });
  if (!response.ok || !response.headers.get('content-type')?.includes('application/json')) {
    throw new Error(`Installed ${path}: expected JSON HTTP 200, got ${response.status}`);
  }
  return response.json();
}
const health = await json('/api/health');
if (health.status !== 'ok') throw new Error('Installed API is not ready.');
const catalog = await json('/api/workshop/chats');
if (!Array.isArray(catalog.items) || !Array.isArray(catalog.owners)) throw new Error('Installed workshop catalog is invalid.');
const plugins = await json('/api/plugins');
if (plugins.apiVersion !== 1 || !Array.isArray(plugins.plugins) || plugins.plugins.some(plugin => !['startup', 'isolated-v1'].includes(plugin.runtimeMode))) {
  throw new Error('Installed plugin catalog does not expose the verified runtimeMode contract.');
}
const directory = resolve('artifacts/plugin-workshop/autonomy-installed-' + randomUUID());
await mkdir(directory, { recursive: true });
const result = {
  passed: true, readOnly: true, installed: true, base, assembly,
  moduleSha256: createHash('sha256').update(bytes).digest('hex'),
  pluginHost, pluginHostSha256: createHash('sha256').update(hostBytes).digest('hex'),
  moduleModifiedAt: (await stat(assembly)).mtime.toISOString(), checkedAt: new Date().toISOString(),
  instructionMarkers: markers, health: health.status, chats: catalog.items.length,
  sourceErrors: catalog.owners.filter(owner => owner.error).length,
  pluginRuntimeModes: [...new Set(plugins.plugins.map(plugin => plugin.runtimeMode))],
  limits: 'Published instructions/runtime-fence implementation + real API/catalog readiness only. Actual pre-work/continuation/recovery and crash/reload are exercised by owned fixtures, not new production model calls or package installation.'
};
await writeFile(resolve(directory, 'result.json'), JSON.stringify(result, null, 2));
console.log('PASS installed read-only autonomy publication, API and workshop catalog. ' + directory);
