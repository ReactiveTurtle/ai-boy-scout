import { Component, input } from '@angular/core';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { ReviewCodeComponent } from '../review-code/review-code.components';
import type { RemarkCardViewModel } from '../../../entities/remark-card.view-model';

@Component({ selector: 'app-remark-card', imports: [IconComponent, MarkdownComponent, ReviewCodeComponent], templateUrl: './remark-card.components.html', styleUrl: './remark-card.components.scss' })
export class RemarkCardComponent {
  readonly vm = input.required<RemarkCardViewModel>();
  readonly separateActions = input(true);
  readonly threadPresentation = input(false);
}
