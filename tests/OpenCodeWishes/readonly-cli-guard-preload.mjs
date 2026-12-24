// Isolated child-process TEST fence. Never imported by the runtime entry.
import { registerHooks, syncBuiltinESMExports } from 'node:module';
import { writeFileSync } from 'node:fs';
import http from 'node:http';
import https from 'node:https';
import net from 'node:net';
import tls from 'node:tls';
import childProcess from 'node:child_process';

const audit = process.env.WISH29_CLI_GUARD_AUDIT;
if (!audit) throw new Error('OFFLINE CLI guard requires OWN audit path');
const counts = { preloadReady: false, sdkLoadAttempts: 0, networkAttempts: 0, childProcessAttempts: 0 };
const save = flag => writeFileSync(audit, JSON.stringify(counts), { encoding: 'utf8', flag });
save('wx');
function block(kind) {
  counts[kind]++; save('w');
  throw new Error(`OFFLINE_CLI_GUARD_BLOCKED:${kind}`);
}
function isSdk(value) {
  const path = decodeURIComponent(String(value)).replaceAll('\\', '/');
  return /(?:^@opencode\/client(?:\/|$)|\/node_modules\/@opencode\/client\/)/i.test(path);
}
registerHooks({ resolve(specifier, context, nextResolve) {
  if (isSdk(specifier)) block('sdkLoadAttempts');
  const resolved = nextResolve(specifier, context);
  if (isSdk(resolved.url)) block('sdkLoadAttempts');
  return resolved;
} });
// Even an accidentally reached SDK import is rejected BEFORE its module body,
// so real Service.discover cannot read its registration or probe the service.
globalThis.fetch = () => block('networkAttempts');
for (const module of [http, https]) for (const name of ['request', 'get']) module[name] = () => block('networkAttempts');
for (const name of ['connect', 'createConnection']) net[name] = () => block('networkAttempts');
net.Socket.prototype.connect = () => block('networkAttempts');
tls.connect = () => block('networkAttempts');
for (const name of ['spawn', 'spawnSync', 'exec', 'execSync', 'execFile', 'execFileSync', 'fork'])
  childProcess[name] = () => block('childProcessAttempts');
syncBuiltinESMExports();
counts.preloadReady = true; save('w');
