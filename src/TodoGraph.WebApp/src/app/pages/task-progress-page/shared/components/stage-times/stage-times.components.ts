import { Component, Input } from '@angular/core';
import type { StageExecutionViewModel } from '../../../entities/task-progress.view-model';
import { StageTimingComponent } from '../stage-timing/stage-timing.components';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { ProcessProgressComponent } from '../process-progress/process-progress.components';
import type { ProcessProgressViewModel } from '../../../entities/process-progress.view-model';

export interface HistoryTimingViewModel {
  elapsedLabel: string;
  processingLabel: string;
  waitingLabel: string;
  note: string;
}

export interface ProcessTimingViewModel {
  startedAt: string | null;
  startedAtLabel: string;
  elapsedLabel: string;
  processingLabel: string;
  waitingLabel: string;
  note: string;
  runLabel: string;
}

@Component({ selector: 'app-stage-times', imports: [StageTimingComponent, IconComponent, ProcessProgressComponent],
  templateUrl: './stage-times.components.html', styleUrl: './stage-times.components.scss' })
export class StageTimesComponent {
  @Input({ required: true }) process: ProcessTimingViewModel | null = null;
  @Input({ required: true }) current: StageExecutionViewModel | null = null;
  @Input({ required: true }) executions: StageExecutionViewModel[] = [];
  @Input({ required: true }) history: HistoryTimingViewModel | null = null;
  @Input({ required: true }) progress: ProcessProgressViewModel | null = null;
}
