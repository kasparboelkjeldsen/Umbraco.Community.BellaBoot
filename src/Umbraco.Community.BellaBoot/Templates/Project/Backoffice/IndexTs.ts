import type { UmbEntryPointOnInit } from '@umbraco-cms/backoffice/extension-api';

// Single entry point for all backoffice extensions in this project.
// Register manifests here (sections, dashboards, property editors, workspace views, ...):
//
//   extensionRegistry.register({
//       type: 'dashboard',
//       alias: '{name}.Dashboard',
//       name: '{name} Dashboard',
//       element: () => import('./dashboards/my-dashboard.ts'),
//       meta: { label: '{name}', pathname: '{el}' },
//   });

export const onInit: UmbEntryPointOnInit = (_host, _extensionRegistry) => {
    console.log('[{name}] backoffice extensions registered');
};
