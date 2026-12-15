import { Component, input } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { GitDiffComponent } from '../../../../../shared/git-diff/git-diff.components';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { CommentDiscussionComponent } from '../comment-discussion/comment-discussion.components';
import { WorktreeReviewViewModel } from '../../../entities/worktree-review.view-model';
import { AiProfileComponent } from '../../../../../shared/components/ai-profile/ai-profile.components';
import { RemarkCardComponent } from '../remark-card/remark-card.components';
import { RemarkSourcePanelComponent } from '../remark-source-panel/remark-source-panel.components';
import { WorktreeRemarksViewModel } from '../../../entities/worktree-remarks.view-model';
@Component({ selector: 'app-worktree-review', imports: [NgTemplateOutlet, ButtonComponent, IconComponent, GitDiffComponent, MarkdownComponent, CommentDiscussionComponent, AiProfileComponent, RemarkCardComponent, RemarkSourcePanelComponent],
  templateUrl: './worktree-review.components.html', styleUrl: './worktree-review.components.scss' })
export class WorktreeReviewComponent { readonly vm = input.required<WorktreeReviewViewModel>(); readonly remarks = input.required<WorktreeRemarksViewModel>(); }
