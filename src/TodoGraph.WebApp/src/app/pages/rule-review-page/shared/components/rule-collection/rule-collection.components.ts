import { Component, input } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RuleCollectionViewModel } from '../../../entities/rule-collection.view-model';
@Component({ selector: 'app-rule-collection', imports: [FormsModule], templateUrl: './rule-collection.components.html', styleUrl: './rule-collection.components.scss' })
export class RuleCollectionComponent { readonly vm = input.required<RuleCollectionViewModel>(); }
