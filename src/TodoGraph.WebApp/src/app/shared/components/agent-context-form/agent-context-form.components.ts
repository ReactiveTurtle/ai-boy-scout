import { Component, ElementRef, input, output, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../core/components/button/button.component';
import { ReplyImageAttachmentsComponent } from '../reply-image-attachments/reply-image-attachments.components';
import { TaskImageListComponent } from '../task-image-list/task-image-list.component';
import { ProjectTaskImageViewModel } from '../../models/todo-graph.models';
import { IconComponent } from '../../../core/components/icon/icon.component';

@Component({
  selector: 'app-agent-context-form',
  imports: [FormsModule, ButtonComponent, ReplyImageAttachmentsComponent, TaskImageListComponent, IconComponent],
  templateUrl: './agent-context-form.components.html',
  styleUrl: './agent-context-form.components.scss',
})
export class AgentContextFormComponent {
  readonly textLabel = input<string>();
  readonly compact = input(false);
  readonly placeholder = input('');
  readonly text = input('');
  readonly textRequired = input(false);
  readonly maxLength = input<number>();
  readonly files = input.required<readonly File[]>();
  readonly attachmentsAvailable = input(true);
  readonly promptImages = input<ProjectTaskImageViewModel[]>([]);
  readonly disabled = input(false);
  readonly submitLabel = input<string>();
  readonly textChange = output<string>();
  readonly filesChange = output<readonly File[]>();
  readonly submitContext = output<void>();
  private readonly textField = viewChild<ElementRef<HTMLTextAreaElement>>('textField');

  focusText(): void { this.textField()?.nativeElement.focus(); }

  submit(): void {
    if (!this.disabled() && this.submitLabel() && (!this.textRequired() || this.text().trim())) {
      this.submitContext.emit();
    }
  }
}
