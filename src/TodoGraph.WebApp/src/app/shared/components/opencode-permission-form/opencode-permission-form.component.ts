import { Component, EventEmitter, Input, Output } from '@angular/core';
import { ButtonComponent } from '../../../core/components/button/button.component';
import { OpenCodePermissionReply, OpenCodePermissionRequestModel } from '../../models/todo-graph.models';

@Component({
  selector: 'app-opencode-permission-form',
  imports: [ButtonComponent],
  templateUrl: './opencode-permission-form.component.html',
  styleUrl: './opencode-permission-form.component.scss',
})
export class OpenCodePermissionFormComponent {
  @Input({ required: true }) permission!: OpenCodePermissionRequestModel;
  @Input() disabled = false;
  @Input() busy = false;
  @Output() reply = new EventEmitter<OpenCodePermissionReply>();

  get reason(): string { const value = this.permission.metadata['reason']; return typeof value === 'string' ? value : ''; }

  submit(value: OpenCodePermissionReply): void {
    if (!this.disabled && !this.busy) this.reply.emit(value);
  }
}
