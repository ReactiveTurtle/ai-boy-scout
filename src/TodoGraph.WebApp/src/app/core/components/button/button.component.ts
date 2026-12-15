import { ChangeDetectionStrategy, Component } from '@angular/core';

@Component({
  selector: 'button[appButton]',
  template: '<ng-content />',
  styleUrl: './button.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ButtonComponent {}
