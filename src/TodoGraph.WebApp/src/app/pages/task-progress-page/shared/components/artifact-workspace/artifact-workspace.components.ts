import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, inject, input, output, signal } from '@angular/core';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { IconComponent } from '../../../../../core/components/icon/icon.component';
import { ArtifactRoleComponent, artifactRoleOptions } from '../../../../../shared/components/artifact-role/artifact-role.components';
import { ImageViewerComponent } from '../../../../../shared/components/image-viewer/image-viewer.components';
import { ArtifactDocumentTypeModel, ArtifactRoleModel, MarkdownCommentAnchorModel, ProjectTaskImageViewModel } from '../../../../../shared/models/todo-graph.models';
import { ArtifactReviewComponent, ArtifactReviewItemViewModel } from '../artifact-review/artifact-review.components';

@Component({
  selector: 'app-artifact-workspace',
  imports: [ButtonComponent, IconComponent, ArtifactReviewComponent, ArtifactRoleComponent, ImageViewerComponent],
  templateUrl: './artifact-workspace.components.html', styleUrl: './artifact-workspace.components.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ArtifactWorkspaceComponent {
  readonly artifacts = input.required<ArtifactReviewItemViewModel[]>();
  readonly images = input.required<ProjectTaskImageViewModel[]>();
  readonly preferredDocumentId = input<string | null>(null);
  readonly drafts = input<Readonly<Record<string, string>>>({});
  readonly busy = input(false);
  readonly canSubmit = input(false);
  readonly canAdopt = input(false);
  readonly draftChange = output<{ artifactId: string; text: string }>();
  readonly addComment = output<{ artifactId: string; anchor: MarkdownCommentAnchorModel | null; images: readonly File[] }>();
  readonly adopt = output<{ artifactId: string; documentType: ArtifactDocumentTypeModel }>();
  readonly roleChange = output<{ artifactId: string; role: ArtifactRoleModel | null }>();
  readonly imageRoleChange = output<{ imageId: string; role: ArtifactRoleModel | null }>();
  readonly selectComment = output<{ id: string; selected: boolean }>();
  readonly submitReview = output<void>();
  readonly selectedRoot = signal<string | null>(null);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly selectedImageId = signal<string | null>(null);
  readonly detailOpen = signal(false);
  readonly openedImageId = signal<string | null>(null);
  readonly currentDocument = computed(() => this.artifacts().find(item => item.rootId === this.selectedRoot())
    ?? this.artifacts().find(item => item.id === this.preferredDocumentId())
    ?? this.artifacts().filter(item => item.documentType === 'Requirements' || item.documentType === 'EngineeringDecisions').at(-1)
    ?? this.artifacts().at(-1) ?? null);
  readonly currentImage = computed(() => this.images().find(image => image.id === this.selectedImageId())
    ?? (!this.currentDocument() ? this.images()[0] : null) ?? null);
  readonly imageGroups = computed(() => artifactRoleOptions.map(option => ({ ...option,
    images: this.images().filter(image => (image.role ?? null) === option.value) })).filter(group => group.images.length));
  readonly documentGroups = computed(() => [
    { label: 'Основные документы', documents: ['Requirements', 'EngineeringDecisions', 'ReviewResolution'].flatMap(type => this.artifacts().filter(item => item.documentType === type)) },
    { label: 'Другие документы', documents: this.artifacts().filter(item => !['Requirements', 'EngineeringDecisions', 'ReviewResolution'].includes(item.documentType ?? '')) },
  ].filter(group => group.documents.length));
  documentLabel(document: ArtifactReviewItemViewModel): string {
    return ({ Requirements: 'Требования', EngineeringDecisions: 'Инженерные решения', ReviewResolution: 'Разбор замечаний' } as Record<string, string>)[document.documentType ?? ''] ?? document.name;
  }
  chooseDocument(rootId: string): void { this.selectedRoot.set(rootId); this.selectedImageId.set(null); this.openDetail(); }
  chooseImage(id: string): void { this.selectedImageId.set(id); this.openDetail(); }
  backToList(): void {
    this.detailOpen.set(false);
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLButtonElement>('.artifact-entry.active')?.focus(), { injector: this.injector });
  }
  private openDetail(): void {
    this.detailOpen.set(true);
    afterNextRender(() => {
      const back = this.host.nativeElement.querySelector<HTMLButtonElement>('.back-to-list');
      if (back?.getClientRects().length) back.focus();
    }, { injector: this.injector });
  }
}
