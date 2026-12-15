import { Component, EventEmitter, Input, Output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { ProcessStageWorkflowModel } from '../../../../../shared/models/todo-graph.models';
import { GraphConnectionDraft } from '../../../entities/process-graph-editor.model';
import { withConditionalRoute, withoutConditionalRoute } from '../../../entities/conditional-routes';
import { ConditionalRouteFieldsComponent } from '../conditional-route-fields/conditional-route-fields.components';

@Component({ selector: 'app-stage-behavior', imports: [FormsModule, ButtonComponent, ConditionalRouteFieldsComponent],
  templateUrl: './stage-behavior.components.html', styleUrl: './stage-behavior.components.scss' })
export class StageBehaviorComponent {
  @Input({ required: true }) criteria = '';
  @Input({ required: true }) workflow: ProcessStageWorkflowModel | null = null;
  @Input({ required: true }) targets: { id: string; label: string }[] = [];
  @Input() interactionsOnly = false;
  @Output() criteriaChange = new EventEmitter<string>();
  @Output() workflowChange = new EventEmitter<ProcessStageWorkflowModel | null>();
  toggle(enabled: boolean): void {
    this.workflow = enabled ? { transitions: [], fields: [], actions: [], requiresApproval: false } : null;
    this.workflowChange.emit(this.workflow);
  }
  patch(patch: Partial<ProcessStageWorkflowModel>): void {
    if (this.workflow) {
      this.workflow = { ...this.workflow, ...patch };
      this.workflowChange.emit(this.workflow);
    }
  }
  route(index: number, patch: Partial<ProcessStageWorkflowModel['transitions'][number]>): void {
    if (this.workflow?.routing === 'Conditions') {
      this.workflow = withConditionalRoute(this.workflow, this.workflow.transitions[index].id, patch);
      this.workflowChange.emit(this.workflow); return;
    }
    this.patch({ transitions: this.workflow!.transitions.map((item, i) => i === index ? { ...item, ...patch } : item) });
  }
  field(index: number, patch: Partial<ProcessStageWorkflowModel['fields'][number]>): void {
    this.patch({ fields: this.workflow!.fields.map((item, i) => i === index ? { ...item, ...patch } : item) });
  }
  action(index: number, patch: Partial<ProcessStageWorkflowModel['actions'][number]>): void {
    const next = this.workflow?.routing === 'Conditions' && patch.isApproval === false ? { ...patch, approvalTransitionId: null } : patch;
    this.patch({ actions: this.workflow!.actions.map((item, i) => i === index ? { ...item, ...next } : item) });
  }
  conditionalFields(index: number): Pick<GraphConnectionDraft, 'label' | 'targetId' | 'condition' | 'requiresApproval'> {
    const route = this.workflow!.transitions[index];
    return { label: route.label ?? '', targetId: route.targetStageId ?? '', condition: route.condition ?? '', requiresApproval: route.requiresApproval ?? false };
  }
  patchConditionalFields(index: number, patch: Partial<GraphConnectionDraft>): void {
    const { targetId, label, condition, requiresApproval } = patch;
    this.route(index, { ...(targetId !== undefined ? { targetStageId: targetId || null } : {}), ...(label !== undefined ? { label } : {}),
      ...(condition !== undefined ? { condition } : {}), ...(requiresApproval !== undefined ? { requiresApproval } : {}) });
  }
  setActionApproval(index: number, approved: boolean): void {
    const item = this.workflow!.actions[index];
    this.action(index, { isApproval: approved, feedbackDocumentType: approved ? null : item.feedbackDocumentType,
      ...(this.workflow?.routing === 'Conditions' && !approved ? { approvalTransitionId: null } : {}) });
  }
  addRoute(): void { this.patch({ transitions: [...this.workflow!.transitions, { id: this.id('route', this.workflow!.transitions), label: 'Новый переход', targetStageId: null,
    ...(this.workflow?.routing === 'Conditions' ? { condition: '', requiresApproval: false } : { requiresCompletion: true }) }] }); }
  addField(): void { this.patch({ fields: [...this.workflow!.fields, { id: this.id('field', this.workflow!.fields), label: 'Новое поле', kind: 'Text', required: false }] }); }
  addAction(): void { this.patch({ actions: [...this.workflow!.actions, { id: this.id('action', this.workflow!.actions), label: 'Продолжить', isApproval: false }] }); }
  removeRoute(index: number): void {
    if (this.workflow?.routing === 'Conditions') {
      this.workflow = withoutConditionalRoute(this.workflow, this.workflow.transitions[index].id); this.workflowChange.emit(this.workflow);
    } else this.patch({ transitions: this.workflow!.transitions.filter((_, i) => i !== index) });
  }
  removeField(index: number): void { this.patch({ fields: this.workflow!.fields.filter((_, i) => i !== index) }); }
  removeAction(index: number): void { this.patch({ actions: this.workflow!.actions.filter((_, i) => i !== index) }); }
  private id(prefix: string, items: { id: string }[]): string {
    let number = 1;
    while (items.some(item => item.id === `${prefix}_${number}`)) number++;
    return `${prefix}_${number}`;
  }
}
