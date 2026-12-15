import { Component, input } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { ButtonComponent } from '../../../../../core/components/button/button.component';
import { ApplicationInstanceViewModel } from '../../../entities/application-instance.view-model';

@Component({
  selector: 'app-application-instance',
  imports: [ButtonComponent, NgTemplateOutlet],
  templateUrl: './application-instance.components.html',
  styleUrl: './application-instance.components.scss',
})
export class ApplicationInstanceComponent {
  readonly vm = input.required<ApplicationInstanceViewModel>();
}
