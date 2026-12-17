import { readFile, writeFile, rename } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
export async function drive(directory, action = 'snapshot', name = action) {
const root = resolve(directory), id = randomUUID();
const temporary = join(root, `request-${id}.tmp`);
await writeFile(temporary, JSON.stringify({ id, action })); await rename(temporary, join(root, 'request.json'));
const deadline = Date.now() + 15000;
let response;
while (Date.now() < deadline) {
  try { const value = JSON.parse(await readFile(join(root, 'response.json'), 'utf8')); if (value.id === id) { response = value; break; } } catch {}
  await setTimeout(100);
}
if (!response) throw new Error('Owned TUI driver did not respond; inspect its visible client and driver-error.txt.');
await writeFile(join(root, `${name}.json`), JSON.stringify(response, null, 2));
await writeFile(join(root, `${name}.txt`), response.text);
return response;
}
if (pathToFileURL(resolve(process.argv[1])).href === import.meta.url) {
  const action = process.argv[3] ?? 'snapshot', response = await drive(process.argv[2], action, process.argv[4] ?? action);
  console.log(JSON.stringify({ action, route: response.route, commands: response.commands, frameCharacters: response.text.length }));
}
