import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ProjectNavigationComponent } from '../../shared/components/project-navigation/project-navigation.components';
import { TODO_GRAPH_API } from '../../shared/services/todo-graph-api.service.interface';
import { RuleReviewViewModel } from './entities/rule-review.view-model';
import { RULE_REVIEW_API } from './shared/services/rule-review-api.service.interface';
import { RuleReviewApiService } from './shared/services/rule-review-api.service';
import { RULE_COLLECTION_API } from './shared/services/rule-collection-api.service.interface';
import { RuleCollectionApiService } from './shared/services/rule-collection-api.service';
import { RuleCollectionComponent } from './shared/components/rule-collection/rule-collection.components';
@Component({ selector: 'app-rule-review-page', imports: [FormsModule, RouterLink, ProjectNavigationComponent, RuleCollectionComponent, NgTemplateOutlet], providers: [RuleReviewApiService, { provide: RULE_REVIEW_API, useExisting: RuleReviewApiService }, RuleCollectionApiService, { provide: RULE_COLLECTION_API, useExisting: RuleCollectionApiService }], templateUrl: './rule-review.page.html', styleUrl: './rule-review.page.scss' })
export class RuleReviewPage implements OnInit, OnDestroy {
  readonly vm = new RuleReviewViewModel(inject(RULE_REVIEW_API), inject(TODO_GRAPH_API), inject(ActivatedRoute), inject(RULE_COLLECTION_API));
  ngOnInit(): void { void this.vm.load(); }
  ngOnDestroy(): void { this.vm.dispose(); }
}
