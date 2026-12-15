import { Component, OnDestroy, inject } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { PluginSlotComponent } from '../../shared/plugins/plugin-slot/plugin-slot.components';
import { PluginService } from '../../shared/plugins/plugin.service';
import { PLUGINS } from '../../shared/plugins/plugin.service.interface';
import { PluginPageViewModel } from './entities/plugin.view-model';
@Component({ selector: 'app-plugin-page', imports: [PluginSlotComponent], providers: [{ provide: PLUGINS, useExisting: PluginService }], templateUrl: './plugin.page.html', styleUrl: './plugin.page.scss' })
export class PluginPage implements OnDestroy { readonly vm = new PluginPageViewModel(inject(PLUGINS), inject(ActivatedRoute)); ngOnDestroy(): void { this.vm.dispose(); } }
