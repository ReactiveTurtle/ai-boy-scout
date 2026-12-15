import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { ManualRouteComponent } from './shared/components/manual-route/manual-route.components';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { OpenCodeQuestionFormComponent } from '../../shared/components/opencode-question-form/opencode-question-form.component';
import { OpenCodePermissionFormComponent } from '../../shared/components/opencode-permission-form/opencode-permission-form.component';
import { TaskImageListComponent } from '../../shared/components/task-image-list/task-image-list.component';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { OPEN_CODE_INBOX } from '../../shared/services/open-code-inbox.service.interface';
import { TaskProgressViewModel } from './entities/task-progress.view-model';
import { ArtifactWorkspaceComponent } from './shared/components/artifact-workspace/artifact-workspace.components';
import { ProcessSwitchComponent } from './shared/components/process-switch/process-switch.components';
import { StageTimesComponent } from './shared/components/stage-times/stage-times.components';
import { StageInteractionComponent } from '../../shared/components/stage-interaction/stage-interaction.components';
import { AgentContextFormComponent } from '../../shared/components/agent-context-form/agent-context-form.components';
import { AgentActivityComponent } from './shared/components/agent-activity/agent-activity.components';
import { TaskPanelsComponent } from './shared/components/task-panels/task-panels.components';
import { StageTimelineComponent } from './shared/components/stage-timeline/stage-timeline.components';
import { StageModelSwitchComponent } from './shared/components/stage-model-switch/stage-model-switch.components';
import { APPLICATION_API } from '../../shared/services/application-api.service.interface';
import { ApplicationInstanceComponent } from './shared/components/application-instance/application-instance.components';
import { MarkdownComponent } from '../../shared/components/markdown/markdown.components';
import { ProcessUpdateComponent } from './shared/components/process-update/process-update.components';
import { TaskSupplementsComponent } from './shared/components/task-supplements/task-supplements.components';
import { TaskAnalysisComponent } from './shared/components/task-analysis/task-analysis.components';
import { PROJECT_NAVIGATION } from '../../shared/services/project-navigation.service.interface';
import { TaskGitComponent } from './shared/components/task-git/task-git.components';
import { TaskDiffComponent } from './shared/components/task-diff/task-diff.components';
import { TASK_GIT_API } from './shared/services/task-git-api.service.interface';
import { TaskGitApiService } from './shared/services/task-git-api.service';
import { STAGE_AUTOMATION_API } from '../../shared/services/stage-automation-api.service.interface';
import { StageAutomationApiService } from '../../shared/services/stage-automation-api.service';
import { StageScriptsComponent } from './shared/components/stage-scripts/stage-scripts.components';
import { TASK_FILE_COMMENTS_API } from './shared/services/task-file-comments-api.service.interface';
import { TaskFileCommentsApiService } from './shared/services/task-file-comments-api.service';
import { TaskSituationComponent } from './shared/components/task-situation/task-situation.components';

@Component({
  selector: 'app-task-progress-page',
  imports: [TaskSituationComponent, ManualRouteComponent, StageScriptsComponent, TaskDiffComponent, TaskGitComponent, RouterLink, ButtonComponent, IconComponent, TaskImageListComponent, OpenCodeQuestionFormComponent, OpenCodePermissionFormComponent, ArtifactWorkspaceComponent, TaskAnalysisComponent, ProcessSwitchComponent, AgentActivityComponent, StageTimesComponent, StageInteractionComponent, AgentContextFormComponent, TaskPanelsComponent, StageTimelineComponent, StageModelSwitchComponent, ApplicationInstanceComponent, MarkdownComponent, ProcessUpdateComponent, TaskSupplementsComponent],
  providers: [{ provide: TASK_GIT_API, useExisting: TaskGitApiService }, { provide: STAGE_AUTOMATION_API, useExisting: StageAutomationApiService }, { provide: TASK_FILE_COMMENTS_API, useExisting: TaskFileCommentsApiService }],
  templateUrl: './task-progress.page.html',
  styleUrl: './task-progress.page.scss',
  host: { '[class.chat-workspace]': 'vm.activePanel() === "progress" && !!vm.run()' },
})
export class TaskProgressPage implements OnInit, OnDestroy {
  readonly vm = new TaskProgressViewModel(inject(TODO_GRAPH_API), inject(ActivatedRoute), inject(Router), inject(OPEN_CODE_INBOX), inject(APPLICATION_API), inject(PROJECT_NAVIGATION), inject(TASK_GIT_API), inject(STAGE_AUTOMATION_API), inject(TASK_FILE_COMMENTS_API));

  ngOnInit(): void { void this.vm.load(); }
  ngOnDestroy(): void { this.vm.dispose(); }
}
