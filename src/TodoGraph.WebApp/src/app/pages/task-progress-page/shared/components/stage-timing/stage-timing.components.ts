import { Component, Input } from '@angular/core';

export interface StageTimingViewModel {
  startedAt: string;
  startedAtLabel: string;
  processingLabel: string;
  waitingLabel: string;
  stateLabel: string;
}

@Component({
  selector: 'app-stage-timing',
  templateUrl: './stage-timing.components.html',
  styleUrl: './stage-timing.components.scss',
})
export class StageTimingComponent {
  @Input({ required: true }) timing: StageTimingViewModel | null = null;
}
