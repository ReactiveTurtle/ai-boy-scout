import { computed, signal } from '@angular/core';
import { OpenCodeInboxItemModel } from '../../../../../../shared/models/todo-graph.models';
import { createStageInteraction, latestMarkdownArtifactIds, stagePromptImages } from '../../../../../../shared/components/stage-interaction/stage-interaction.view-model';
import { TodoGraphApiServiceInterface } from '../../../../../../shared/services/todo-graph-api.service.interface';
import { OpenCodeInboxServiceInterface } from '../../../../../../shared/services/open-code-inbox.service.interface';
import { apiErrorMessage } from '../../../../../../shared/utils/api-error-message';
import { emptyProcessInboxResponseModel, ProcessInboxResponseModel } from './process-inbox-response.model';
import { InboxMotionServiceInterface } from '../../../services/inbox-motion.service.interface';

export class ProcessInboxResponseViewModel {
  readonly images = signal<readonly File[]>([]);
  private readonly model = signal(emptyProcessInboxResponseModel());
  private loadRevision = 0;
  readonly loading = computed(() => this.model().loading);
  readonly busy = computed(() => this.model().busy !== null);
  readonly submitting = computed(() => this.model().busy === 'reply');
  readonly reformulating = computed(() => this.model().busy === 'reformulate');
  readonly continuing = computed(() => this.model().busy === 'continue');
  readonly submitted = computed(() => this.model().submitted);
  readonly error = computed(() => this.model().error);
  readonly response = computed(() => this.model().response);
  readonly prompt = computed(() => this.model().details?.run.currentUserPrompt ?? this.model().item?.userPrompt ?? '');
  readonly interaction = computed(() => createStageInteraction(this.model().details?.run ?? null, this.model().values, this.model().details?.comments ?? []));
  readonly blocked = computed(() => this.model().item?.processStatus === 'Blocked');
  readonly canContinue = computed(() => this.model().details?.run.canRequestStageResult ?? false);
  readonly processError = computed(() => this.model().details?.run.error ?? this.model().item?.processError ?? '');
  readonly manualRoute = computed(() => this.model().details?.run.isWaitingForRoute ?? false);
  readonly plain = computed(() => this.model().details?.run.status === 'WaitingForUser' && !this.manualRoute() && !this.interaction());
  readonly promptImages = computed(() => {
    const { item, details } = this.model();
    return stagePromptImages(details?.run, item?.projectId, item?.projectTaskId);
  });
  readonly documents = computed(() => {
    const run = this.model().details?.run;
    if (!run) return [];
    const ids = new Set(latestMarkdownArtifactIds(run));
    return run.artifacts.filter(artifact => ids.has(artifact.id)).map(artifact => ({ id: artifact.id, name: artifact.name }));
  });

  constructor(private readonly api: TodoGraphApiServiceInterface, private readonly inbox: OpenCodeInboxServiceInterface,
    private readonly motion: InboxMotionServiceInterface) {}

  async load(item: OpenCodeInboxItemModel): Promise<void> {
    if (this.model().item?.id === item.id) return;
    this.model.set({ ...emptyProcessInboxResponseModel(), item });
    this.images.set([]);
    await this.reload();
  }

  async reload(): Promise<void> {
    const item = this.model().item;
    if (!item || this.busy()) return;
    const revision = ++this.loadRevision;
    this.update({ loading: true, error: null });
    try {
      const details = item.processStatus === 'Blocked'
        ? { run: await this.api.getProcessRun(item.projectId!, item.projectTaskId!), comments: [] }
        : await this.api.getProcessInboxDetails(item.id);
      if (revision !== this.loadRevision) return;
      if (!details.run || details.run.id !== item.processRunId || details.run.status !== item.processStatus ||
          item.processStatus === 'Blocked' && details.run.error !== item.processError)
        throw new Error('Запрос уже обработан. Обновите входящие.');
      this.update({ details: { run: details.run, comments: details.comments }, loading: false });
    } catch (error) {
      if (revision !== this.loadRevision) return;
      this.update({ loading: false, error: apiErrorMessage(error, 'Не удалось загрузить форму ответа.') });
      void this.inbox.refresh();
    }
  }

  setResponse(response: string): void { this.update({ response }); }
  setInput(change: { id: string; value: string }): void {
    this.update({ values: { ...this.model().values, [change.id]: change.value } });
  }

  async reply(): Promise<void> {
    if (!this.plain() || this.busy() || this.submitted()) return;
    const response = this.response().trim();
    if (!response) { this.update({ error: 'Введите ответ, чтобы продолжить этап.' }); return; }
    await this.perform('reply', () => this.api.replyToProcessInbox(this.model().item!.id, response, this.images()));
  }


  async reformulate(): Promise<void> {
    if (!this.plain() || this.busy() || this.submitted()) return;
    await this.perform('reformulate', () => this.api.reformulateProcessInbox(this.model().item!.id));
  }

  async continueStage(): Promise<void> {
    const item = this.model().item;
    const run = this.model().details?.run;
    if (!item?.projectId || !item.projectTaskId || !run?.canRequestStageResult || !run.currentStageExecutionId || this.busy() || this.submitted()) return;
    await this.perform('continue', () => this.api.requestStageResult(item.projectId!, item.projectTaskId!, run.id,
      run.currentStageExecutionId!, run.currentStageResumeLogSequence));
  }

  async act(actionId: string): Promise<void> {
    const run = this.model().details?.run;
    const interaction = this.interaction();
    if (!run?.pendingInteractionId || !run.currentStageExecutionId || !interaction || this.busy() || this.submitted()) return;
    for (const field of interaction.fields) {
      if (field.required && (!field.value.trim() || field.kind === 'Checkbox' && field.value !== 'true')) {
        this.update({ error: `Заполните обязательное поле «${field.label}».` });
        return;
      }
    }
    await this.perform('action', () => this.api.continueProcessInbox(this.model().item!.id, {
      expectedRunId: run.id, executionId: run.currentStageExecutionId!, interactionId: run.pendingInteractionId!,
      actionId, values: this.model().values, artifactIds: latestMarkdownArtifactIds(run),
    }, this.images()));
  }

  private async perform(busy: ProcessInboxResponseModel['busy'], action: () => Promise<unknown>): Promise<void> {
    this.update({ busy, error: null });
    try {
      await this.motion.run(this.model().item!, 'send', async () => {
        await action();
        await this.inbox.refresh();
      });
      this.images.set([]);
      this.update({ busy: null, submitted: true, response: '', values: {} });
    } catch (error) {
      this.update({ busy: null, error: apiErrorMessage(error, 'Не удалось отправить ответ. Ваш ввод сохранён.') });
      void this.inbox.refresh();
    }
  }

  private update(patch: Partial<ProcessInboxResponseModel>): void {
    this.model.update(current => ({ ...current, ...patch }));
  }
}
