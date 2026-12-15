import { Component, input, output } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';

export interface TaskSituationViewModel {
  status: string;
  result: string;
  blocker: string | null;
  attention: string;
  needsAction: boolean;
}

@Component({ selector: 'app-task-situation', imports: [ButtonComponent, IconComponent],
  templateUrl: './task-situation.components.html', styleUrl: './task-situation.components.scss' })
export class TaskSituationComponent {
  readonly view = input.required<TaskSituationViewModel>();
  readonly decision = output<void>();
  readonly artifacts = output<void>();
}
