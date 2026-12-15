import { Component, EventEmitter, Input, Output } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';

@Component({
  selector: 'app-process-update',
  imports: [ButtonComponent, IconComponent],
  templateUrl: './process-update.components.html',
  styleUrl: './process-update.components.scss',
})
export class ProcessUpdateComponent {
  @Input({ required: true }) busy = false;
  @Input({ required: true }) versionTransition: string | null = null;
  @Output() refresh = new EventEmitter<'MatchingStage' | 'Ai'>();
}
