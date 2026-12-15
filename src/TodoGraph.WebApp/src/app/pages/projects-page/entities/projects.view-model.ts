import { computed, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { ProjectModel } from '../../../shared/models/todo-graph.models';
import { emptyProjectsPageModel, ProjectsPageModel } from './projects.model';
import { PinnedItems, PinSnapshot } from '../../../../../../ui/pinned-items';

export interface ProjectCardViewModel {
  id: string;
  name: string;
  fullPath: string;
  initial: string;
  pinned: boolean;
}

export class ProjectsViewModel {
  private readonly model = signal(emptyProjectsPageModel());
  private readonly pinState = signal<PinSnapshot>({ pinned: new Set(), loaded: false, error: null });
  private readonly pins: PinnedItems = new PinnedItems('projects', () => this.pinState.set(this.pins.snapshot));
  readonly pinError = computed(() => this.pinState().error);
  readonly pinsReady = computed(() => this.pinState().loaded);
  readonly pinMessage = signal('');
  readonly projects = computed(() => this.model().projects.map((project) => this.toProjectCard(project))
    .sort((left, right) => Number(right.pinned) - Number(left.pinned)));
  readonly projectName = computed(() => this.model().projectName);
  readonly fullPath = computed(() => this.model().fullPath);
  readonly showCreateForm = computed(() => this.model().showCreateForm);
  readonly loading = computed(() => this.model().loading);
  readonly saving = computed(() => this.model().saving);
  readonly choosingFolder = computed(() => this.model().choosingFolder);
  readonly error = computed(() => this.model().error);
  readonly projectCount = computed(() => this.model().projects.length);

  constructor(
    private readonly api: TodoGraphApiServiceInterface,
    private readonly router: Router,
  ) { this.pins.connect(); }

  dispose(): void { this.pins.dispose(); }
  retryPins(): void { this.pinMessage.set(''); this.pins.refresh(); }
  togglePin(projectId: string): void {
    this.pinMessage.set('');
    const pinned = !this.pinState().pinned.has(projectId);
    if (this.pins.set(projectId, pinned)) this.pinMessage.set(pinned ? 'Проект закреплён вверху списка.' : 'Закрепление проекта снято.');
  }

  async load(): Promise<void> {
    this.update({ loading: true, error: null });
    try {
      const projects = await this.api.listProjects();
      this.pins.watch(projects.map(project => project.id));
      this.update({ projects, loading: false });
    } catch (error) {
      this.update({ loading: false, error: apiErrorMessage(error, 'Не удалось загрузить проекты.') });
    }
  }

  setProjectName(value: string): void { this.update({ projectName: value }); }
  setFullPath(value: string): void { this.update({ fullPath: value }); }
  openCreateForm(): void { this.update({ showCreateForm: true, error: null }); }
  closeCreateForm(): void { this.update({ showCreateForm: false, projectName: '', fullPath: '', error: null }); }

  async chooseFolder(): Promise<void> {
    if (this.model().choosingFolder) return;
    this.update({ choosingFolder: true, error: null });
    try {
      const fullPath = await this.api.chooseProjectFolder();
      if (fullPath) this.update({ fullPath });
    } catch (error) {
      this.update({ error: apiErrorMessage(error, 'Не удалось открыть окно выбора папки.') });
    } finally {
      this.update({ choosingFolder: false });
    }
  }

  async createProject(): Promise<void> {
    const name = this.model().projectName.trim();
    const fullPath = this.model().fullPath.trim();
    if (!name || !fullPath) {
      this.update({ error: 'Укажите название проекта и абсолютный путь к папке.' });
      return;
    }

    this.update({ saving: true, error: null });
    try {
      const project = await this.api.createProject(name, fullPath);
      this.pins.watch([...this.model().projects.map(item => item.id), project.id]);
      this.update({
        projects: [...this.model().projects, project].sort((left, right) => left.name.localeCompare(right.name)),
        saving: false,
      });
      this.closeCreateForm();
      await this.router.navigate(['/projects', project.id]);
    } catch (error) {
      this.update({ saving: false, error: apiErrorMessage(error, 'Не удалось создать проект.') });
    }
  }

  openProject(projectId: string): void {
    void this.router.navigate(['/projects', projectId]);
  }

  private toProjectCard(project: ProjectModel): ProjectCardViewModel {
    return { id: project.id, name: project.name, fullPath: project.fullPath, initial: project.name.slice(0, 1).toUpperCase(), pinned: this.pinState().pinned.has(project.id) };
  }

  private update(patch: Partial<ProjectsPageModel>): void {
    this.model.update((current) => ({ ...current, ...patch }));
  }
}
