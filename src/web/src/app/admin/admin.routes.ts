import type { Routes } from '@angular/router';
import { AdminLayout } from './admin-layout';
import { mayLeave } from './leave';

/** Each screen's path is what notices and the Status page's warnings link to. */
export const adminRoutes: Routes = [
  {
    path: '',
    component: AdminLayout,
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'status' },
      {
        path: 'status',
        title: 'Status · Administration · Breaking B',
        loadComponent: () => import('./status-page').then((m) => m.StatusPage),
      },
      {
        path: 'releases',
        title: 'Releases · Administration · Breaking B',
        loadComponent: () => import('./releases-page').then((m) => m.ReleasesPage),
      },
      {
        path: 'sources',
        title: 'Sources · Administration · Breaking B',
        canDeactivate: [mayLeave],
        loadComponent: () => import('./sources-page').then((m) => m.SourcesPage),
      },
      {
        path: 'licenses',
        title: 'Licenses · Administration · Breaking B',
        loadComponent: () => import('./licenses-page').then((m) => m.LicensesPage),
      },
      {
        path: 'cpt',
        title: 'CPT content · Administration · Breaking B',
        canDeactivate: [mayLeave],
        loadComponent: () => import('./cpt-page').then((m) => m.CptPage),
      },
      {
        path: 'documents',
        title: 'Documents · Administration · Breaking B',
        loadComponent: () => import('./documents-page').then((m) => m.DocumentsPage),
      },
      {
        path: 'settings',
        title: 'Settings · Administration · Breaking B',
        canDeactivate: [mayLeave],
        loadComponent: () => import('./settings-page').then((m) => m.SettingsPage),
      },
      {
        path: 'webhooks',
        title: 'Webhooks · Administration · Breaking B',
        loadComponent: () => import('./webhooks-page').then((m) => m.WebhooksPage),
      },
      {
        path: 'roles',
        title: 'Roles · Administration · Breaking B',
        loadComponent: () => import('./roles-page').then((m) => m.RolesPage),
      },
      {
        path: 'audit',
        title: 'Audit log · Administration · Breaking B',
        loadComponent: () => import('./audit-page').then((m) => m.AuditPage),
      },
    ],
  },
];
