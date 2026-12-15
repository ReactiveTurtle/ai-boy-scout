import { computed, signal } from '@angular/core';
import { AiProfileAddress, AiProfileController, AiProfileState, AiProfileTransport, AiProfileModel } from '../../../../../../../ui/ai-profile-controller';

export interface AiProfileSelection { model: string; variant: string; ready: boolean; loading: boolean; error: string; models: readonly AiProfileModel[]; }
export class AiProfileViewModel {
  readonly state = signal<AiProfileState | null>(null);
  readonly variants = computed(() => this.state()?.models.find(item => item.id === this.state()?.model)?.variants ?? []);
  readonly source = computed(() => { this.state(); return this.controller.sourceLabel; });
  readonly invalid = computed(() => { this.state(); return this.controller.invalid; });
  readonly missingModel = computed(() => !!this.state()?.model && !this.state()?.models.some(item => item.id === this.state()?.model));
  readonly missingVariant = computed(() => !!this.state()?.variant && !this.variants().includes(this.state()?.variant ?? ''));
  readonly controller: AiProfileController;
  constructor(readonly address: AiProfileAddress, api: AiProfileTransport, notify: (selection: AiProfileSelection) => void) {
    this.controller = new AiProfileController(address, state => {
      this.state.set(state);
      notify({ model: this.controller.ready ? state.model : '', variant: state.variant, ready: this.controller.ready,
        loading: state.loading || state.saving, error: state.error || this.controller.invalid, models: state.models });
    }, api);
  }
  dispose(): void { this.controller.dispose(); }
}
