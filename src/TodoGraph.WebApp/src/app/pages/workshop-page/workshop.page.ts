import { Component, inject, OnDestroy } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { IconComponent } from '../../core/components/icon/icon.component';
import { MarkdownComponent } from '../../shared/components/markdown/markdown.components';
import { WorkshopViewModel } from './entities/workshop.view-model';
import { WORKSHOP } from './shared/workshop.service.interface';
import { WorkshopService } from './shared/workshop.service';
import { WORKSHOP_ATTENTION } from '../../shared/services/workshop-attention.service.interface';
import { WorkshopIntegrationComponent } from './shared/components/workshop-integration/workshop-integration.components';
import { WorkshopInspectorComponent } from './shared/components/workshop-inspector/workshop-inspector.components';
import { WorkshopProgressComponent } from './shared/components/workshop-progress/workshop-progress.components';
import { ReplyImageAttachmentsComponent } from '../../shared/components/reply-image-attachments/reply-image-attachments.components';
import { TaskImageListComponent } from '../../shared/components/task-image-list/task-image-list.component';
@Component({ selector: 'app-workshop-page', imports: [FormsModule, IconComponent, MarkdownComponent, WorkshopIntegrationComponent, WorkshopInspectorComponent, WorkshopProgressComponent, ReplyImageAttachmentsComponent, TaskImageListComponent],
  providers: [{ provide: WORKSHOP, useClass: WorkshopService }], templateUrl: './workshop.page.html', styleUrl: './workshop.page.scss' })
export class WorkshopPage implements OnDestroy {
  readonly vm = new WorkshopViewModel(inject(WORKSHOP), inject(WORKSHOP_ATTENTION));
  constructor() {
    const route = inject(ActivatedRoute), router = inject(Router);
    route.queryParamMap.pipe(takeUntilDestroyed()).subscribe(params => {
      if (params.get('attention') !== '1') return;
      void this.vm.openAttention();
      void router.navigate([], { relativeTo: route, queryParams: { attention: null }, queryParamsHandling: 'merge', replaceUrl: true });
    });
  }
  ngOnDestroy(): void { this.vm.dispose(); }
}
