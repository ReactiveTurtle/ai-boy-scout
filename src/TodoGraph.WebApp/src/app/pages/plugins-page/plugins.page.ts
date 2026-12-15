import { Component, inject } from '@angular/core';
import { ButtonComponent } from '../../core/components/button/button.component';
import { IconComponent } from '../../core/components/icon/icon.component';
import { PluginService } from '../../shared/plugins/plugin.service';
import { PLUGINS } from '../../shared/plugins/plugin.service.interface';
import { PluginsViewModel } from './entities/plugins.view-model';
import { PluginSlotComponent } from '../../shared/plugins/plugin-slot/plugin-slot.components';
@Component({ selector: 'app-plugins-page', imports: [ButtonComponent, IconComponent, PluginSlotComponent], providers: [{ provide: PLUGINS, useExisting: PluginService }], templateUrl: './plugins.page.html', styleUrl: './plugins.page.scss' })
export class PluginsPage { readonly vm = new PluginsViewModel(inject(PLUGINS)); }
