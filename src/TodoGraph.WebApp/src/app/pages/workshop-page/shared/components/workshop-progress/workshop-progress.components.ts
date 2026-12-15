import { Component, input, output } from '@angular/core';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { WorkshopProgressView } from '../../../entities/workshop-progress.view-model';

@Component({ selector: 'app-workshop-progress', imports: [IconComponent],
  host: { class: 'execution-bar', '[attr.aria-busy]': 'vm().spinning', '[class.needs-decision]': 'vm().needsDecision' },
  templateUrl: './workshop-progress.components.html', styleUrl: './workshop-progress.components.scss' })
export class WorkshopProgressComponent {
  readonly vm = input.required<WorkshopProgressView>();
  readonly action = output<'stop' | 'reconcile'>();
}
