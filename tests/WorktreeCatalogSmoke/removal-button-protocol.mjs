import { spawn } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { protocolMetadata } from './screenshot-protocol-model.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]);
await mkdir(output, { recursive: false });
const browserOutput = join(output, 'browser'), pending = new Map(), calls = [], targets = [], resources = [];
let remainder = '', received = 0, dropped = 0;
const key = row => `${row.sessionId ?? ''}:${row.id}`;
const child = spawn(process.execPath, [resolve('tests/WorktreeCatalogSmoke/removal-button-browser.mjs'), browserOutput, ...process.argv.slice(3)], {
  env: { ...process.env, DEBUG: 'pw:protocol', PROJECT_CONTENT_CHROME_MODE: 'normal' }, stdio: ['ignore', 'pipe', 'pipe']
});
child.stdout.on('data', data => process.stdout.write(data));
child.stderr.on('data', data => {
  remainder += data.toString();
  const lines = remainder.split('\n'); remainder = lines.pop();
  for (const line of lines) {
    const row = protocolMetadata(line, 'verification');
    if (!row) continue; // Never persist raw protocol payloads or page data.
    if (['Target.attachedToTarget', 'Network.requestWillBeSent', 'Network.responseReceived', 'Fetch.requestPaused'].includes(row.method)) {
      const match = line.replace(/\u001b\[[0-9;]*m/g, '').match(/pw:protocol\s+◀ RECV\s+(\{.*\})/);
      const data = match && JSON.parse(match[1]), params = data?.params;
      if (row.method === 'Target.attachedToTarget' && targets.length < 100) targets.push({ at: row.at, parentSessionId: row.sessionId, sessionId: params.sessionId, type: params.targetInfo.type, targetId: params.targetInfo.targetId });
      if (params && resources.length < 2000 && row.method !== 'Target.attachedToTarget') {
        const url = new URL(params.request?.url ?? params.response?.url);
        if (url.pathname.endsWith('.woff2') || params.type === 'Document') resources.push({ at: row.at, sessionId: row.sessionId, event: row.method, requestId: params.requestId, networkId: params.networkId, path: url.pathname, type: params.type ?? params.resourceType, status: params.response?.status });
      }
    }
    if (row.id === undefined) { received++; continue; }
    if (row.direction === 'send') {
      const call = { id: row.id, sessionId: row.sessionId, method: row.method, sentAt: row.at };
      if (calls.length < 5000) { calls.push(call); pending.set(key(row), call); } else dropped++;
    } else {
      received++;
      const call = pending.get(key(row));
      if (call) { call.receivedAt = row.at; call.milliseconds = Date.parse(row.at) - Date.parse(call.sentAt); call.errorCode = row.errorCode; pending.delete(key(row)); }
    }
  }
});
const code = await new Promise((done, reject) => { child.once('error', reject); child.once('close', done); });
const result = { diagnosticsOnly: true, code, received, dropped, unresolved: [...pending.values()], targets, resources, calls };
await writeFile(join(output, 'protocol-metadata.json'), JSON.stringify(result, null, 2));
console.log(JSON.stringify({ output, code, received, dropped, unresolved: result.unresolved }, null, 2));
process.exitCode = code ?? 1;
