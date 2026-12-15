import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';

export interface ProcessProfileEditorViewModel {
  name: string;
  model: string;
  variant: string;
  prompt: string;
  busy: boolean;
  groups: { providerId: string; models: { id: string; name: string }[] }[];
  variants: { id: string; label: string }[];
}

@Component({
  selector: 'app-process-profile', imports: [FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './process-profile.components.html', styleUrl: './process-profile.components.scss',
})
export class ProcessProfileComponent {
  readonly state = input.required<ProcessProfileEditorViewModel>();
  readonly nameChange = output<string>();
  readonly modelChange = output<string>();
  readonly variantChange = output<string>();
  readonly promptChange = output<string>();
  readonly saveProfile = output<void>();
}
