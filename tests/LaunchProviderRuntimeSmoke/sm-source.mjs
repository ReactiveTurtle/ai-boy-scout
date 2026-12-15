import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

// Test tooling only: project-owned authoring sources are explicit inputs, never
// a production fallback for an unavailable installed plugin.
export const smSource = resolve(process.env.SM_LAUNCH_SOURCE ?? 'C:/projects/service-management/.todograph/plugins/service-management-launch');
export const smWebFile = name => join(smSource, 'Web', name);
export const importSmWeb = name => import(pathToFileURL(smWebFile(name)).href);
