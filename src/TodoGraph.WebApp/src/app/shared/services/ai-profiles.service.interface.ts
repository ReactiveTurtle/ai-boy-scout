import { InjectionToken } from '@angular/core';
import { AiProfileTransport } from '../../../../../ui/ai-profile-controller';

export interface AiProfilesServiceInterface extends AiProfileTransport {}
export const AI_PROFILES = new InjectionToken<AiProfilesServiceInterface>('AI_PROFILES');
