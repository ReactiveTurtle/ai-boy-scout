import { Component, computed, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';

export interface ProcessSwitchOptionViewModel {
  id: string;
  name: string;
  ready: boolean;
}

@Component({
  selector: 'app-process-switch',
  imports: [FormsModule, ButtonComponent],
  templateUrl: './process-switch.components.html',
  styleUrl: './process-switch.components.scss',
})
export class ProcessSwitchComponent {
  readonly expanded = signal(false);
  readonly options = input.required<ProcessSwitchOptionViewModel[]>();
  readonly selectedProcessId = input.required<string>();
  readonly busy = input.required<boolean>();
  readonly switching = input.required<boolean>();
  readonly selectionChange = output<string>();
  readonly switchProcess = output<void>();
  readonly selectedReady = computed(() => this.options().some(option => option.id === this.selectedProcessId() && option.ready));
  applySelection(): void {
    if (this.busy() || !this.selectedReady()) return;
    this.switchProcess.emit();
    this.expanded.set(false);
  }
}
