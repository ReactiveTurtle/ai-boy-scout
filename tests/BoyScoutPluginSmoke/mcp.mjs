import assert from 'node:assert/strict';
import { mkdirSync, rmdirSync, existsSync, writeFileSync } from 'node:fs';
import { resolve, join } from 'node:path';
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [api, first, second, output, dll] = process.argv.slice(2);
const startup = join(output, 'mcp-cwd'); mkdirSync(startup);
const forbiddenDatabase = join(output, 'must-not-create.db');
const transport = new StdioClientTransport({ command: 'dotnet', args: [resolve(dll)], cwd: startup,
  env: { ...process.env, BOY_SCOUT_API_URL: api, BOY_SCOUT_MCP_SHARED: 'true', BOY_SCOUT_DB: forbiddenDatabase }, stderr: 'pipe' });
let sequence = 0, stderr = ''; const pending = new Map();
transport.stderr.on('data', chunk => stderr = (stderr + chunk).slice(-12000));
transport.onmessage = message => { const waiter = pending.get(message.id); if (!waiter) return; clearTimeout(waiter.timer); pending.delete(message.id); message.error ? waiter.reject(new Error(JSON.stringify(message.error))) : waiter.resolve(message.result); };
const fail = error => { for (const waiter of pending.values()) { clearTimeout(waiter.timer); waiter.reject(error); } pending.clear(); };
transport.onerror = fail; transport.onclose = () => fail(new Error('MCP closed. ' + stderr));
function request(method, params = {}) {
  const id = ++sequence;
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => { pending.delete(id); reject(new Error('Timeout ' + method + ': ' + stderr)); }, 45000);
    pending.set(id, { resolve, reject, timer });
    transport.send({ jsonrpc: '2.0', id, method, params: { ...params, _meta: {
      'io.modelcontextprotocol/protocolVersion': '2026-07-28', 'io.modelcontextprotocol/clientInfo': { name: 'boy-scout-plugin-smoke', version: '1.0.0' }, 'io.modelcontextprotocol/clientCapabilities': {},
    } } }).catch(fail);
  });
}
const call = (name, args) => request('tools/call', { name, arguments: args });
const decode = result => { assert(!result.isError, result.content?.[0]?.text); return JSON.parse(result.content[0].text); };
try {
  await transport.start(); const discovery = await request('server/discover'); assert(discovery.supportedVersions.includes('2026-07-28'));
  assert.match(discovery.instructions, /plugin/i); assert.match(discovery.instructions, /absolute.*project|project.*absolute/i);
  const tools = await request('tools/list'); assert.deepEqual(tools.tools.map(tool => tool.name).sort(), ['boy_scout_add', 'boy_scout_get', 'boy_scout_list', 'boy_scout_update_status']);
  assert('suggested_action' in tools.tools.find(tool => tool.name === 'boy_scout_add').inputSchema.properties);
  rmdirSync(startup); assert(!existsSync(startup), 'MCP retained startup worktree as OS CWD');
  const input = { project: first, title: 'Stdio HTTP adapter', observation: 'Verified observation through actual MCP protocol.', suggested_action: 'Proposed follow-up', discovered_during: 'stdio-smoke' };
  const created = decode(await call('boy_scout_add', input));
  const repeated = decode(await call('boy_scout_add', input)); assert.equal(repeated.id, created.id);
  assert.equal(created.project, first); assert.equal(created.suggested_action, input.suggested_action); assert.equal(created.discovered_during, input.discovered_during);
  const other = decode(await call('boy_scout_add', { ...input, project: second })); assert.notEqual(created.id, other.id);
  assert(decode(await call('boy_scout_list', { project: first })).some(row => row.id === created.id));
  assert(!decode(await call('boy_scout_list', { project: first })).some(row => row.id === other.id));
  assert.equal(decode(await call('boy_scout_get', { id: created.id })).observation, input.observation);
  assert.equal(decode(await call('boy_scout_update_status', { id: other.id, status: 'resolved' })).status, 'resolved');
  for (const project of [undefined, '', '.', '../wrong', 'C:relative']) {
    const result = await call('boy_scout_add', { ...input, project }); assert(result.isError, 'Invalid shared project accepted: ' + project);
  }
  assert(!existsSync(forbiddenDatabase), 'MCP opened or created legacy storage');
  writeFileSync(join(output, 'mcp-result.json'), JSON.stringify({ passed: true, protocol: '2026-07-28', allFourTools: true, sharedProjectBoundaries: true, stableReceipt: true, noDatabase: true, noWorktreeHandle: true }, null, 2));
  console.log('PASS actual MCP stdio protocol→guarded plugin HTTP, two projects, snake_case, stable receipts and no DB/CWD handle.');
} finally { await transport.close(); }
