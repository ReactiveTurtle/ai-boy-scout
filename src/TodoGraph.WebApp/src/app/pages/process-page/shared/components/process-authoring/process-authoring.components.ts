import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { ProcessAuthoringViewModel } from '../../../entities/process-authoring.view-model';

@Component({
  selector: 'app-process-authoring',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[class.embedded]': 'embedded()' },
  imports: [FormsModule, ButtonComponent],
  templateUrl: './process-authoring.components.html',
  styleUrl: './process-authoring.components.scss',
})
export class ProcessAuthoringComponent {
  readonly embedded = input(false);
  readonly state = input.required<ProcessAuthoringViewModel>();
  readonly sourceChange = output<string>();
  readonly saveSource = output<void>();
  readonly reloadSource = output<void>();
  readonly refreshVersions = output<void>();
  readonly previewVersion = output<number>();
  readonly closePreview = output<void>();
  readonly restoreVersion = output<void>();
}
