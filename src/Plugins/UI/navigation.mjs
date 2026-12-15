/**
 * Request navigation inside the current worktree, never to an arbitrary URL/project.
 * Supported intent: {slot:'worktree.tab', alias, query?:Record<string,string>, fragment?:string}.
 * Alias: 1..64 lower-case ASCII letters/digits/hyphens, starting with a letter;
 * work/changes are reserved. Query: <=16 keys (ASCII identifier, <=64 chars),
 * string values <=1024 chars; fragment <=256 chars; aggregate text <=4096 chars.
 * Control characters, unknown fields and address/reserved query keys are refused.
 * Boolean means a compatible current host handled the request, NOT that routing
 * succeeded or a target was installed/enabled. A handled refusal is shown by host.
 * False means unsupported/invalid/unhandled: retain input and show a local error.
 * The host independently validates scope, lifetime, intent and current availability.
 */
export function navigateContribution(element, intent) {
  const normalized = normalize(intent);
  if (!normalized) return false;
  try {
    if (typeof element?.dispatchEvent !== 'function') return false;
    return !element.dispatchEvent(new CustomEvent('pluginnavigate', {
      detail: normalized, cancelable: true, bubbles: true, composed: true,
    }));
  } catch { return false; }
}

const fields = new Set(['slot', 'alias', 'query', 'fragment']);
const protectedKeys = new Set(['directory', 'projectid', 'tab', 'root', 'repositorypath', 'constructor', 'prototype']);
const controls = /[\u0000-\u001f\u007f]/;
function plain(value) {
  return value !== null && typeof value === 'object' && [Object.prototype, null].includes(Object.getPrototypeOf(value));
}
function normalize(value) {
  try {
    if (!plain(value) || !Object.hasOwn(value, 'slot') || !Object.hasOwn(value, 'alias') || Reflect.ownKeys(value).some(key => !fields.has(key))) return null;
    if (value.slot !== 'worktree.tab' || typeof value.alias !== 'string' || !/^[a-z][a-z0-9-]{0,63}$/.test(value.alias) || ['work', 'changes'].includes(value.alias)) return null;
    const result = { slot: 'worktree.tab', alias: value.alias }; let size = value.alias.length;
    if (Object.hasOwn(value, 'query')) {
      if (!plain(value.query)) return null;
      const keys = Reflect.ownKeys(value.query); if (keys.length > 16) return null;
      const query = {};
      for (const key of keys) {
        const text = value.query[key];
        if (typeof key !== 'string' || !/^[A-Za-z][A-Za-z0-9_-]{0,63}$/.test(key) || protectedKeys.has(key.toLowerCase()) || typeof text !== 'string' || text.length > 1024 || controls.test(text)) return null;
        size += key.length + text.length; if (size > 4096) return null; query[key] = text;
      }
      result.query = query;
    }
    if (Object.hasOwn(value, 'fragment')) {
      if (typeof value.fragment !== 'string' || value.fragment.length > 256 || controls.test(value.fragment)) return null;
      size += value.fragment.length; result.fragment = value.fragment;
    }
    return size <= 4096 ? result : null;
  } catch { return null; }
}
