import { Component, EventEmitter, Input, OnChanges, Output, SimpleChanges, inject, signal } from '@angular/core';
import { ButtonComponent } from '../../../core/components/button/button.component';
import { OpenCodeInboxItemModel, OpenCodeQuestionDraftModel } from '../../models/todo-graph.models';
import { OPEN_CODE_INBOX } from '../../services/open-code-inbox.service.interface';
import { MarkdownComponent } from '../markdown/markdown.components';
import { AgentContextFormComponent } from '../agent-context-form/agent-context-form.components';

export interface QuestionReply { answers: string[][]; images: readonly File[]; }

const CUSTOM_ANSWER = '__opencode_custom_answer__';

@Component({
  selector: 'app-opencode-question-form',
  imports: [ButtonComponent, MarkdownComponent, AgentContextFormComponent],
  templateUrl: './opencode-question-form.component.html',
  styleUrl: './opencode-question-form.component.scss',
})
export class OpenCodeQuestionFormComponent implements OnChanges {
  @Input({ required: true }) item!: OpenCodeInboxItemModel;
  @Input() disabled = false;
  @Input() busy = false;
  @Output() answer = new EventEmitter<QuestionReply>();
  @Output() reject = new EventEmitter<void>();
  private readonly inbox = inject(OPEN_CODE_INBOX);
  readonly draft = signal<OpenCodeQuestionDraftModel>({ currentQuestionIndex: 0, selectedAnswers: [], customAnswers: [] });
  readonly images = signal<readonly File[]>([]);
  canAttachImages(): boolean { return !!this.item.projectTaskId && !!this.item.processRunId; }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['item'] && this.item?.question) {
      if (changes['item'].previousValue?.id !== this.item.id) this.images.set([]);
      this.draft.set(this.inbox.getQuestionDraft(this.item.id, this.item.question.questions.length));
    }
  }

  currentQuestionIndex(): number { return this.draft().currentQuestionIndex; }
  questionCount(): number { return this.item.question?.questions.length ?? 0; }
  currentQuestion() { return this.item.question?.questions[this.currentQuestionIndex()] ?? null; }
  isLastQuestion(): boolean { return this.currentQuestionIndex() >= this.questionCount() - 1; }

  isOptionSelected(questionIndex: number, label: string): boolean {
    return this.draft().selectedAnswers[questionIndex]?.includes(label) ?? false;
  }

  isCustomSelected(questionIndex: number): boolean {
    return this.draft().selectedAnswers[questionIndex]?.includes(CUSTOM_ANSWER) ?? false;
  }

  customAnswer(questionIndex: number): string { return this.draft().customAnswers[questionIndex] ?? ''; }

  setCustomAnswer(questionIndex: number, value: string): void {
    const draft = this.copyCurrentDraft();
    draft.customAnswers[questionIndex] = value;
    this.save(draft);
  }

  toggleOption(questionIndex: number, label: string, selected: boolean): void {
    const question = this.item.question?.questions[questionIndex];
    if (!question) return;
    const draft = this.copyCurrentDraft();
    draft.selectedAnswers[questionIndex] = this.toggle(draft.selectedAnswers[questionIndex] ?? [], label, selected, question.multiple);
    this.save(draft);
  }

  toggleCustom(questionIndex: number, selected: boolean): void {
    const question = this.item.question?.questions[questionIndex];
    if (!question?.custom) return;
    const draft = this.copyCurrentDraft();
    draft.selectedAnswers[questionIndex] = this.toggle(draft.selectedAnswers[questionIndex] ?? [], CUSTOM_ANSWER, selected, question.multiple);
    this.save(draft);
  }

  canContinue(questionIndex: number): boolean {
    const selected = this.draft().selectedAnswers[questionIndex] ?? [];
    return selected.length > 0 && (!selected.includes(CUSTOM_ANSWER) || Boolean(this.customAnswer(questionIndex).trim()));
  }

  canSubmit(): boolean {
    return Array.from({ length: this.questionCount() }, (_, index) => this.canContinue(index)).every(Boolean);
  }

  previous(): void {
    const index = this.currentQuestionIndex();
    if (index <= 0) return;
    const draft = this.copyCurrentDraft();
    draft.currentQuestionIndex = index - 1;
    this.save(draft);
  }

  next(): void {
    const index = this.currentQuestionIndex();
    if (index >= this.questionCount() - 1 || !this.canContinue(index)) return;
    const draft = this.copyCurrentDraft();
    draft.currentQuestionIndex = index + 1;
    this.save(draft);
  }

  submit(): void {
    if (this.disabled || this.busy || !this.canSubmit()) return;
    const answers = this.draft().selectedAnswers.map((selected, index) =>
      selected.map(answer => answer === CUSTOM_ANSWER ? this.customAnswer(index).trim() : answer).filter(Boolean));
    this.answer.emit({ answers, images: this.images() });
  }

  rejectQuestion(): void {
    if (!this.disabled && !this.busy) this.reject.emit();
  }

  private copyCurrentDraft(): OpenCodeQuestionDraftModel {
    const current = this.draft();
    return {
      currentQuestionIndex: current.currentQuestionIndex,
      selectedAnswers: Array.from({ length: this.questionCount() }, (_, index) => [...(current.selectedAnswers[index] ?? [])]),
      customAnswers: Array.from({ length: this.questionCount() }, (_, index) => current.customAnswers[index] ?? ''),
    };
  }

  private save(draft: OpenCodeQuestionDraftModel): void {
    this.draft.set(draft);
    this.inbox.saveQuestionDraft(this.item.id, draft);
  }

  private toggle(current: string[], answer: string, selected: boolean, multiple: boolean): string[] {
    if (!multiple) return selected ? [answer] : current.filter(value => value !== answer);
    if (selected) return current.includes(answer) ? current : [...current, answer];
    return current.filter(value => value !== answer);
  }
}
