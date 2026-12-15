import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';

@Component({
  selector: 'app-process-loading', imports: [ButtonComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './process-loading.components.html', styleUrl: './process-loading.components.scss',
})
export class ProcessLoadingComponent {
  readonly error = input<string | null>(null);
  readonly retry = output<void>();
}
