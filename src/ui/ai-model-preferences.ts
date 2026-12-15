/** Browser-only defaults, not authorization or an instruction to start an AI request. */
export type AiModelPurpose = 'commit' | 'remarks' | 'chat' | `plugin:${string}`;
export interface AiModelPreference { model: string; variant: string; }
interface AvailableModel { id: string; variants: readonly string[]; }

function projectKey(purpose: AiModelPurpose, projectId: string): string {
  return `todograph.ai-model.v1.${encodeURIComponent(purpose)}.${encodeURIComponent(projectId)}`;
}
function worktreeKey(purpose: AiModelPurpose, projectId: string, directory: string): string {
  return `${projectKey(purpose, projectId)}.worktree.${encodeURIComponent(directory.replace(/\\/g, '/').replace(/\/+$/, ''))}`;
}
function read(key: string): AiModelPreference | null {
  try {
    const value: unknown = JSON.parse(globalThis.localStorage?.getItem(key) ?? 'null');
    if (!value || typeof value !== 'object' || Array.isArray(value)) return null;
    const profile = value as Record<string, unknown>;
    return typeof profile['model'] === 'string' && typeof profile['variant'] === 'string'
      ? { model: profile['model'], variant: profile['variant'] } : null;
  } catch { return null; }
}
export function readAiModelPreference(purpose: AiModelPurpose, projectId: string, directory = '', projectFallback = true): AiModelPreference | null {
  if (!projectId) return null;
  return (directory ? read(worktreeKey(purpose, projectId, directory)) : null) ?? (!directory || projectFallback ? read(projectKey(purpose, projectId)) : null);
}
export function saveAiModelPreference(purpose: AiModelPurpose, projectId: string, directory: string, profile: AiModelPreference): void {
  if (!projectId) return;
  const value = JSON.stringify({ model: profile.model, variant: profile.variant });
  // Each write is best-effort: storage failures must not prevent manual selection.
  for (const key of [projectKey(purpose, projectId), ...(directory ? [worktreeKey(purpose, projectId, directory)] : [])]) {
    try { globalThis.localStorage?.setItem(key, value); } catch { /* Browser preference only. */ }
  }
}
export function availableAiModelPreference(profile: AiModelPreference | null, models: readonly AvailableModel[]): AiModelPreference {
  const model = models.find(model => model.id === profile?.model);
  return model ? { model: model.id, variant: model.variants.includes(profile!.variant) ? profile!.variant : '' } : { model: '', variant: '' };
}
