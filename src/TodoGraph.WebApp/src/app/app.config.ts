import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { TodoGraphApiService } from './shared/services/todo-graph-api.service';
import { TODO_GRAPH_API } from './shared/services/todo-graph-api.service.interface';
import { OpenCodeInboxService } from './shared/services/open-code-inbox.service';
import { OPEN_CODE_INBOX } from './shared/services/open-code-inbox.service.interface';
import { routes } from './app.routes';
import { APPLICATION_API } from './shared/services/application-api.service.interface';
import { ApplicationApiService } from './shared/services/application-api.service';
import { PROJECT_NAVIGATION } from './shared/services/project-navigation.service.interface';
import { ProjectNavigationService } from './shared/services/project-navigation.service';
import { INBOX_SOUND } from './shared/services/inbox-sound.service.interface';
import { InboxSoundService } from './shared/services/inbox-sound.service';
import { WORKSHOP_ATTENTION } from './shared/services/workshop-attention.service.interface';
import { WorkshopAttentionService } from './shared/services/workshop-attention.service';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    provideHttpClient(),
    { provide: TODO_GRAPH_API, useExisting: TodoGraphApiService },
    { provide: APPLICATION_API, useExisting: ApplicationApiService },
    { provide: OPEN_CODE_INBOX, useExisting: OpenCodeInboxService },
    { provide: WORKSHOP_ATTENTION, useExisting: WorkshopAttentionService },
    { provide: INBOX_SOUND, useExisting: InboxSoundService },
    { provide: PROJECT_NAVIGATION, useExisting: ProjectNavigationService },
  ]
};
