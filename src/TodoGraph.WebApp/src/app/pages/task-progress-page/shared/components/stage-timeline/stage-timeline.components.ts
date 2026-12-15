import { Component, input, output } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { StageTimingComponent } from '../stage-timing/stage-timing.components';
import type { StageTimelineViewModel } from '../../../entities/task-progress.view-model';
import { TaskImageListComponent } from '../../../../../shared/components/task-image-list/task-image-list.component';
import { ProcessProgressComponent } from '../process-progress/process-progress.components';
import type { ProcessProgressViewModel } from '../../../entities/process-progress.view-model';

@Component({
  selector: 'app-stage-timeline',
  imports: [ButtonComponent, StageTimingComponent, TaskImageListComponent, ProcessProgressComponent],
  templateUrl: './stage-timeline.components.html',
  styleUrl: './stage-timeline.components.scss',
})
export class StageTimelineComponent {
  readonly stages = input.required<StageTimelineViewModel[]>();
  readonly progress = input<ProcessProgressViewModel | null>(null);
  readonly loading = input(false);
  readonly error = input<string | null>(null);
  readonly hasMore = input(false);
  readonly totals = input<{ processing: string; waiting: string; unknown: number; unknownRefreshes: number; refreshes: number; asOf: string } | null>(null);
  readonly loadMore = output<void>();
  readonly retry = output<void>();
}
