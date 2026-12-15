import { DOCUMENT, NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, OnInit, afterRenderEffect, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { ProcessViewModel } from './entities/process.view-model';
import { StageBehaviorComponent } from './shared/components/stage-behavior/stage-behavior.components';
import { ProcessGraphComponent } from './shared/components/process-graph/process-graph.components';
import { PROCESS_GRAPH_LAYOUT } from './shared/services/process-graph-layout.service.interface';
import { ProcessGraphLayoutService } from './shared/services/process-graph-layout.service';
import { ProcessAuthoringComponent } from './shared/components/process-authoring/process-authoring.components';
import { ProcessGraphEditorComponent } from './shared/components/process-graph-editor/process-graph-editor.components';
import { ProcessProfileComponent } from './shared/components/process-profile/process-profile.components';
import { ProcessLoadingComponent } from './shared/components/process-loading/process-loading.components';
import { PROCESS_GRAPH_ROUTING } from './shared/services/process-graph-routing.service.interface';
import { ProcessGraphRoutingService } from './shared/services/process-graph-routing.service';

@Component({
  selector: 'app-process-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[class.graph-workspace]': 'vm.graphExpanded()', '(window:beforeunload)': 'vm.confirmLeave($event)' },
  imports: [FormsModule, ButtonComponent, IconComponent, StageBehaviorComponent, ProcessGraphComponent, ProcessAuthoringComponent, ProcessGraphEditorComponent, ProcessProfileComponent, ProcessLoadingComponent, NgTemplateOutlet],
  providers: [{ provide: PROCESS_GRAPH_LAYOUT, useClass: ProcessGraphLayoutService }, { provide: PROCESS_GRAPH_ROUTING, useClass: ProcessGraphRoutingService }],
  templateUrl: './process.page.html',
  styleUrl: './process.page.scss',
})
export class ProcessPage implements OnInit {
  private readonly document = inject(DOCUMENT);
  readonly vm = new ProcessViewModel(inject(TODO_GRAPH_API), inject(PROCESS_GRAPH_LAYOUT), inject(PROCESS_GRAPH_ROUTING));

  constructor() {
    afterRenderEffect(() => {
      const request = this.vm.stageFocusRequest();
      if (!request) return;
      const editor = this.document.getElementById(`stage-editor-${request.id}`);
      editor?.scrollIntoView({ behavior: 'smooth', block: 'center' });
      editor?.focus({ preventScroll: true });
    });
  }

  ngOnInit(): void {
    void this.vm.load();
  }
}
