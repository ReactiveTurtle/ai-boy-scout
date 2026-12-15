import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { REPOSITORY_GIT_API } from '../../shared/services/repository-git-api.service.interface';
import { RepositoryGitApiService } from '../../shared/services/repository-git-api.service';
import { WorktreeViewModel } from './entities/worktree.view-model';
import { WORKTREE_WORK_API } from './shared/services/worktree-work-api.service.interface';
import { WorktreeWorkApiService } from './shared/services/worktree-work-api.service';
import { WorktreeWorkComponent } from './shared/components/worktree-work/worktree-work.components';
import { PluginSlotComponent } from '../../shared/plugins/plugin-slot/plugin-slot.components';
import { NgTemplateOutlet } from '@angular/common';
import { PLUGINS } from '../../shared/plugins/plugin.service.interface';
import { PluginService } from '../../shared/plugins/plugin.service';

@Component({ selector: 'app-worktree-page', host: { '[class.chat-workspace]': "vm.section() === 'work'", '[class.has-plugin-panels]': 'vm.panels.available().length > 0' }, imports: [RouterLink, ButtonComponent, IconComponent, WorktreeWorkComponent, PluginSlotComponent, NgTemplateOutlet],
  providers: [{ provide: PLUGINS, useExisting: PluginService }, { provide: REPOSITORY_GIT_API, useExisting: RepositoryGitApiService }, { provide: WORKTREE_WORK_API, useExisting: WorktreeWorkApiService }], templateUrl: './worktree.page.html', styleUrl: './worktree.page.scss' })
export class WorktreePage implements OnInit, OnDestroy {
  readonly vm = new WorktreeViewModel(inject(TODO_GRAPH_API), inject(REPOSITORY_GIT_API), inject(ActivatedRoute), inject(Router), inject(WORKTREE_WORK_API), inject(PLUGINS));
  ngOnInit(): void { void this.vm.load(); }
  ngOnDestroy(): void { this.vm.dispose(); }
}
