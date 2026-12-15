import { ChangeDetectionStrategy, Component, input, numberAttribute } from '@angular/core';

@Component({
  selector: 'app-icon',
  templateUrl: './icon.component.html',
  styleUrl: './icon.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[style.font-size.px]': 'size()' },
})
export class IconComponent {
  readonly name = input.required<string>();
  readonly size = input<number, string | number>(20, { transform: numberAttribute });
}
