import { Component, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { bootstrapApplication } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { App } from '../../src/app/app';
import { ProjectPage } from '../../src/app/pages/project-page/project.page';
import { ProjectSettingsPage } from '../../src/app/pages/project-settings-page/project-settings.page';
import { TodoGraphApiService } from '../../src/app/shared/services/todo-graph-api.service';
import { TODO_GRAPH_API } from '../../src/app/shared/services/todo-graph-api.service.interface';
import { ApplicationApiService } from '../../src/app/shared/services/application-api.service';
import { APPLICATION_API } from '../../src/app/shared/services/application-api.service.interface';
import { OpenCodeInboxService } from '../../src/app/shared/services/open-code-inbox.service';
import { OPEN_CODE_INBOX } from '../../src/app/shared/services/open-code-inbox.service.interface';

// Compile the real project page and shell independently of concurrently edited pages.
// Navigation targets only verify routing; their own screens are outside this fixture.
@Component({ template: '<p>Navigation target</p>' })
class NavigationTarget {}

bootstrapApplication(App, {
  providers: [
    provideBrowserGlobalErrorListeners(), provideHttpClient(),
    provideRouter([
      { path: 'projects/:projectId/tasks/:taskId', component: NavigationTarget },
      { path: 'projects/:projectId/settings', component: ProjectSettingsPage },
      { path: 'projects/:projectId', component: ProjectPage },
      { path: '**', component: NavigationTarget },
    ]),
    { provide: TODO_GRAPH_API, useExisting: TodoGraphApiService },
    { provide: APPLICATION_API, useExisting: ApplicationApiService },
    { provide: OPEN_CODE_INBOX, useExisting: OpenCodeInboxService },
  ],
}).catch(error => console.error(error));
