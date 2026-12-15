import { Component, computed, effect, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AiProfileAddress } from '../../../../../../ui/ai-profile-controller';
import { AiProfilesService } from '../../services/ai-profiles.service';
import { AI_PROFILES } from '../../services/ai-profiles.service.interface';
import { AiProfileSelection, AiProfileViewModel } from './entities/ai-profile.view-model';
import { ButtonComponent } from '../../../core/components/button/button.component';

@Component({ selector: 'app-ai-profile', imports: [RouterLink, ButtonComponent],
  providers: [{ provide: AI_PROFILES, useExisting: AiProfilesService }], templateUrl: './ai-profile.components.html', styleUrl: './ai-profile.components.scss' })
export class AiProfileComponent {
  readonly address = input.required<AiProfileAddress>();
  readonly disabled = input(false);
  readonly modelLabel = input('Модель ИИ');
  readonly variantLabel = input('Вариант размышлений');
  readonly profileChange = output<AiProfileSelection>();
  readonly vm = signal<AiProfileViewModel | null>(null);
  private readonly key = computed(() => JSON.stringify(this.address()));
  private readonly api = inject(AI_PROFILES);
  constructor() {
    effect(cleanup => {
      const vm = new AiProfileViewModel(JSON.parse(this.key()) as AiProfileAddress, this.api, selection => this.profileChange.emit(selection));
      this.vm.set(vm); void vm.controller.load(); cleanup(() => vm.dispose());
    });
  }
}
