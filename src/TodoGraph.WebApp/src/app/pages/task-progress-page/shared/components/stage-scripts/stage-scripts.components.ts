import { Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { StageScriptsViewModel } from '../../../entities/stage-scripts.view-model';
@Component({ selector: 'app-stage-scripts', imports: [RouterLink, ButtonComponent],
  templateUrl: './stage-scripts.components.html', styleUrl: './stage-scripts.components.scss' })
export class StageScriptsComponent { readonly vm = input.required<StageScriptsViewModel>(); }
