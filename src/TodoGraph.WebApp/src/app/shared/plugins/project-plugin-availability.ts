import { ProjectPluginAvailability, ProjectPluginState } from './plugin.service.interface';

/** Additive snapshot for persistent surfaces; legacy adapters need not supply a timestamp. */
export function confirmedProjectAvailability(state: ProjectPluginState | undefined): ProjectPluginAvailability | null {
  return state?.confirmed ?? (state?.catalog && !state.loading && !state.error ? { catalog: state.catalog, updatedAt: null } : null);
}
