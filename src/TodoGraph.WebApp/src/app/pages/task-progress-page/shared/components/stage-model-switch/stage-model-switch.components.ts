import { Component, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';

export interface StageModelSwitchViewModel {
  currentModel: string;
  currentVariant: string | null;
  options: { id: string; label: string }[];
  variants: string[];
  selectedModel: string;
  selectedVariant: string;
  loading: boolean;
  busy: boolean;
  canSubmit: boolean;
  error: string | null;
}

@Component({ selector: 'app-stage-model-switch', imports: [FormsModule, ButtonComponent],
  templateUrl: './stage-model-switch.components.html', styleUrl: './stage-model-switch.components.scss' })
export class StageModelSwitchComponent {
  readonly view = input.required<StageModelSwitchViewModel>();
  readonly modelChange = output<string>();
  readonly variantChange = output<string>();
  readonly reload = output<void>();
  readonly apply = output<void>();
}
