import { ChangeDetectionStrategy, Component, ElementRef, computed, effect, inject, input, output } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { MarkdownComponent } from '../../../../../shared/components/markdown/markdown.components';
import { OpenCodePermissionFormComponent } from '../../../../../shared/components/opencode-permission-form/opencode-permission-form.component';
import { OpenCodeQuestionFormComponent, QuestionReply } from '../../../../../shared/components/opencode-question-form/opencode-question-form.component';
import { OpenCodeInboxItemModel, OpenCodePermissionReply } from '../../../../../shared/models/todo-graph.models';
import { ProcessInboxPresentation, InboxSessionReplyDraft } from '../../../entities/inbox.model';
import { ProcessInboxResponseComponent } from '../process-inbox-response/process-inbox-response.components';
import { inboxExitDurationMs, InboxExitKind } from '../../services/inbox-motion.service.interface';

@Component({
  selector: 'app-inbox-card',
  imports: [RouterLink, FormsModule, DatePipe, ButtonComponent, IconComponent, MarkdownComponent, OpenCodePermissionFormComponent, OpenCodeQuestionFormComponent, ProcessInboxResponseComponent],
  templateUrl: './inbox-card.components.html',
  styleUrl: './inbox-card.components.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '[class.exit-send]': 'exitKind() === "send"',
    '[class.exit-read]': 'exitKind() === "read"',
    '[attr.inert]': 'exitKind() ? "" : null',
    '[style.--inbox-exit-duration]': 'exitDuration',
  },
})
export class InboxCardComponent {
  readonly exitDuration = `${inboxExitDurationMs}ms`;
  readonly exitKind = input<InboxExitKind | null>(null);
  readonly item = input.required<OpenCodeInboxItemModel>();
  readonly notificationMessage = computed(() => this.item().sessionCompletion?.fullMessage || this.item().notification?.message || '');
  readonly notificationPreview = computed(() => this.item().sessionCompletion && this.notificationMessage().length > 800
    ? this.notificationMessage().slice(0, 800).trimEnd() + '…' : this.notificationMessage());
  readonly presentation = input<ProcessInboxPresentation | null>(null);
  readonly requestLabel = input.required<string>();
  readonly projectLabel = input.required<string>();
  readonly available = input.required<boolean>();
  readonly busy = input.required<boolean>();
  readonly permissionReply = output<OpenCodePermissionReply>();
  readonly notificationRead = output<void>();
  readonly sessionReply = input<InboxSessionReplyDraft>({ open: false, text: '' });
  readonly sessionReplyToggle = output<void>();
  readonly sessionReplyText = output<string>();
  readonly sessionReplySend = output<void>();
  readonly questionAnswer = output<QuestionReply>();
  readonly questionReject = output<void>();

  constructor() {
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    effect(() => {
      if (this.exitKind()) host.style.setProperty('--inbox-card-height', `${host.getBoundingClientRect().height}px`);
      else host.style.removeProperty('--inbox-card-height');
    });
  }
}
