import { Component, input } from '@angular/core';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { ReviewCodeViewModel } from '../../../entities/review-code.view-model';

@Component({ selector: 'app-review-code', imports: [IconComponent], templateUrl: './review-code.components.html', styleUrl: './review-code.components.scss' })
export class ReviewCodeComponent {
  readonly vm = input.required<ReviewCodeViewModel>();
}
