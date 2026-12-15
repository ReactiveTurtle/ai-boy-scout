import { Routes } from '@angular/router';
import type { ProcessPage } from './pages/process-page/process.page';

export const routes: Routes = [
  { path: 'workshop', loadComponent: () => import('./pages/workshop-page/workshop.page').then(module => module.WorkshopPage) },
  { path: 'extensions/plugin-workshop', pathMatch: 'full', redirectTo: 'workshop' },
  { path: 'plugins', loadComponent: () => import('./pages/plugins-page/plugins.page').then(module => module.PluginsPage) },
  { path: 'extensions/:pluginId', loadComponent: () => import('./pages/plugin-page/plugin.page').then(module => module.PluginPage) },
  {
    path: '',
    pathMatch: 'full',
    loadComponent: () => import('./pages/projects-page/projects.page').then((module) => module.ProjectsPage),
  },
  {
    path: 'projects/:projectId/tasks/:taskId',
    loadComponent: () => import('./pages/task-progress-page/task-progress.page').then((module) => module.TaskProgressPage),
  },
  {
    path: 'projects/:projectId/rules',
    loadComponent: () => import('./pages/rule-review-page/rule-review.page').then(module => module.RuleReviewPage),
  },
  {
    path: 'projects/:projectId/tasks/:taskId/rule-review',
    loadComponent: () => import('./pages/rule-review-page/rule-review.page').then(module => module.RuleReviewPage),
  },
  {
    path: 'projects/:projectId/extensions/:pluginId/:element',
    loadComponent: () => import('./pages/project-extension-page/project-extension.page').then(module => module.ProjectExtensionPage),
  },
  {
    path: 'projects/:projectId/content',
    loadComponent: () => import('./pages/project-content-page/project-content.page').then(module => module.ProjectContentPage),
  },
  {
    path: 'projects/:projectId/settings',
    loadComponent: () => import('./pages/project-settings-page/project-settings.page').then((module) => module.ProjectSettingsPage),
  },
  {
    path: 'projects/:projectId/worktree',
    loadComponent: () => import('./pages/worktree-page/worktree.page').then(module => module.WorktreePage),
  },
  {
    path: 'projects/:projectId/tasks',
    loadComponent: () => import('./pages/project-page/project.page').then(module => module.ProjectPage),
  },
  {
    path: 'projects/:projectId',
    loadComponent: () => import('./pages/repository-page/repository.page').then(module => module.RepositoryPage),
  },
  {
    path: 'processes',
    canDeactivate: [(page: ProcessPage) => page.vm.confirmNavigation()],
    loadComponent: () => import('./pages/process-page/process.page').then((module) => module.ProcessPage),
  },
  {
    path: 'inbox',
    loadComponent: () => import('./pages/inbox-page/inbox.page').then((module) => module.InboxPage),
  },
  { path: '**', redirectTo: '' },
];
