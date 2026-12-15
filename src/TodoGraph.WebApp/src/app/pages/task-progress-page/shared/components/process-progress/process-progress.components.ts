import { Component, input } from '@angular/core';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import type { ProcessProgressViewModel } from '../../../entities/process-progress.view-model';

@Component({
  selector: 'app-process-progress',
  imports: [IconComponent],
  templateUrl: './process-progress.components.html',
  styleUrl: './process-progress.components.scss',
})
export class ProcessProgressComponent {
  readonly progress = input.required<ProcessProgressViewModel>();
  readonly variant = input<'compact' | 'strip'>('compact');
}
