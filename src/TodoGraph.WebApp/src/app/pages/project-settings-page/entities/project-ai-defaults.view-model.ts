import { computed, signal } from '@angular/core';
import { AiProfileController, AiProfileState } from '../../../../../../ui/ai-profile-controller';
import { AiProfilesServiceInterface } from '../../../shared/services/ai-profiles.service.interface';

export class ProjectAiDefaultsViewModel {
  readonly controller: AiProfileController;
  readonly state = signal<AiProfileState>({ models: [], model: '', variant: '', source: 'unset', revision: 0, loading: true, saving: false, loaded: false, dirty: false, error: '', notice: '', saved: null, hasOverride: false });
  readonly variants = computed(() => this.state().models.find(model => model.id === this.state().model)?.variants ?? []);
  readonly missingModel = computed(() => !!this.state().model && !this.state().models.some(model => model.id === this.state().model));
  readonly missingVariant = computed(() => !!this.state().variant && !this.variants().includes(this.state().variant));
  readonly invalid = computed(() => { this.state(); return this.controller.invalid; });
  readonly canSave = computed(() => this.state().loaded && !this.state().loading && !this.state().saving && this.state().dirty && !this.invalid());
  constructor(api: AiProfilesServiceInterface, projectId: string) { this.controller = new AiProfileController({ projectId }, value => this.state.set(value), api); }
  load(): Promise<void> { return this.controller.load(); }
  dispose(): void { this.controller.dispose(); }
}
