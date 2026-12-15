import { Component, OnInit, inject } from '@angular/core';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { OPEN_CODE_INBOX } from '../../shared/services/open-code-inbox.service.interface';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { InboxViewModel } from './entities/inbox.view-model';
import { InboxCardComponent } from './shared/components/inbox-card/inbox-card.components';
import { INBOX_SOUND } from '../../shared/services/inbox-sound.service.interface';
import { InboxMotionService } from './shared/services/inbox-motion.service';
import { INBOX_MOTION } from './shared/services/inbox-motion.service.interface';

@Component({
  selector: 'app-inbox-page',
  imports: [ButtonComponent, IconComponent, InboxCardComponent],
  templateUrl: './inbox.page.html',
  styleUrl: './inbox.page.scss',
  providers: [{ provide: INBOX_MOTION, useClass: InboxMotionService }],
})
export class InboxPage implements OnInit {
  readonly vm = new InboxViewModel(inject(OPEN_CODE_INBOX), inject(TODO_GRAPH_API), inject(INBOX_MOTION), inject(INBOX_SOUND));

  ngOnInit(): void { void this.vm.refresh(); }
}
