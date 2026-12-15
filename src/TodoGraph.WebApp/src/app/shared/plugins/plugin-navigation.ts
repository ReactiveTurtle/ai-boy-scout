import type { PluginContext } from './plugin.service.interface';

export interface PluginNavigationIntent { slot: 'worktree.tab'; alias: string; query?: Record<string, string>; fragment?: string; }
export interface PluginNavigationRequest {
  intent: PluginNavigationIntent;
  scope: Pick<PluginContext, 'projectId' | 'directory' | 'epoch' | 'active'>;
  /** Host-owned synchronous acknowledgement, never supplied by plugin event data. */
  accept(): void;
}

const fields = new Set(['slot', 'alias', 'query', 'fragment']);
const protectedKeys = new Set(['directory', 'projectid', 'tab', 'root', 'repositorypath', 'constructor', 'prototype']);
const controls = /[\u0000-\u001f\u007f]/;
function plain(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && [Object.prototype, null].includes(Object.getPrototypeOf(value));
}

/** Independent host validation/copy; SDK validation is convenience, not enforcement. */
export function readPluginNavigationIntent(value: unknown): PluginNavigationIntent | null {
  try {
    if (!plain(value) || !Object.hasOwn(value, 'slot') || !Object.hasOwn(value, 'alias') || Reflect.ownKeys(value).some(key => !fields.has(key as string))) return null;
    const alias = value['alias'];
    if (value['slot'] !== 'worktree.tab' || typeof alias !== 'string' || !/^[a-z][a-z0-9-]{0,63}$/.test(alias) || ['work', 'changes'].includes(alias)) return null;
    const result: PluginNavigationIntent = { slot: 'worktree.tab', alias }; let size = alias.length;
    if (Object.hasOwn(value, 'query')) {
      const supplied = value['query']; if (!plain(supplied)) return null;
      const keys = Reflect.ownKeys(supplied); if (keys.length > 16) return null;
      const query: Record<string, string> = {};
      for (const key of keys) {
        if (typeof key !== 'string' || !/^[A-Za-z][A-Za-z0-9_-]{0,63}$/.test(key) || protectedKeys.has(key.toLowerCase())) return null;
        const text = supplied[key];
        if (typeof text !== 'string' || text.length > 1024 || controls.test(text)) return null;
        size += key.length + text.length; if (size > 4096) return null; query[key] = text;
      }
      result.query = query;
    }
    if (Object.hasOwn(value, 'fragment')) {
      const fragment = value['fragment'];
      if (typeof fragment !== 'string' || fragment.length > 256 || controls.test(fragment)) return null;
      size += fragment.length; result.fragment = fragment;
    }
    return size <= 4096 ? result : null;
  } catch { return null; }
}
