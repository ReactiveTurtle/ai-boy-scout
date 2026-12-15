import assert from 'node:assert/strict';
import { pluginHttpError } from '../../src/Plugins/UI/http-error.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
assert.match(pluginHttpError(400, {}), /интерфейс и сервер TodoGraph обновлены вместе/);
assert.notEqual(pluginHttpError(400, {}), 'HTTP 400');
assert.equal(pluginHttpError(409, { error: 'Worktree уже в очереди' }), 'Worktree уже в очереди');
assert.equal(pluginHttpError(400, { detail: 'Неизвестное поле includeIgnored' }), 'Неизвестное поле includeIgnored');
assert.equal(pluginHttpError(400, { errors: { directory: ['Нужен абсолютный путь'], requestId: ['Нужен RequestId', 'Нужен RequestId'] } }), 'Нужен абсолютный путь Нужен RequestId');
assert.match(pluginHttpError(503, null), /перед повторной отправкой/);
assert.match(pluginHttpError(403, {}), /включён ли плагин/);
assert.equal(pluginHttpError(422, { title: 'Проверьте данные' }), 'Проверьте данные');
console.log('PASS plugin HTTP errors: empty 400, ProblemDetails/domain/validation errors, safe failure guidance.');
