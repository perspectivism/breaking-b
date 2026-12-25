import { inject, isDevMode } from '@angular/core';
import { Routes } from '@angular/router';
import { AccountService } from './core/account';
import type { JobPage } from './jobs/job-page';
import { rest } from './core/rest';

export const routes: Routes = [
  {
    path: '',
    title: 'Breaking B',
    loadComponent: () =>
      import('./worksheet/worksheet-page').then((m) => rest().then(() => m.WorksheetPage)),
  },
  {
    path: 'about',
    title: 'About · Breaking B',
    loadComponent: () => import('./pages/about').then((m) => m.About),
  },
  {
    path: 'connect-ai',
    title: 'Connect an AI assistant · Breaking B',
    loadComponent: () => import('./pages/connect-ai').then((m) => m.ConnectAi),
  },
  {
    path: 'data',
    title: 'Medicare data · Breaking B',
    loadComponent: () => import('./pages/medicare-data').then((m) => m.MedicareData),
  },
  {
    path: 'glossary',
    title: 'Glossary · Breaking B',
    loadComponent: () => import('./pages/glossary').then((m) => m.Glossary),
  },
  {
    // A paid lookup an agent asked for, confirmed by its signed-in person (MCP-01).
    path: 'approve/:id',
    title: 'Approve a web lookup · Breaking B',
    loadComponent: () => import('./lookup/approve-page').then((m) => m.ApprovePage),
  },
  {
    // Bulk jobs need a User or Admin account; the API refuses everyone else anyway (BULK-01).
    path: 'jobs',
    canMatch: [() => inject(AccountService).jobs$],
    children: [
      {
        path: '',
        title: 'Bulk jobs · Breaking B',
        loadComponent: () => import('./jobs/jobs-page').then((m) => m.JobsPage),
      },
      {
        path: ':id',
        title: 'Bulk job · Breaking B',
        canDeactivate: [(page: JobPage) => page.mayLeave()],
        loadComponent: () => import('./jobs/job-page').then((m) => m.JobPage),
      },
    ],
  },
  {
    // Hidden from everyone else; the API refuses them anyway (ADR 0011).
    path: 'admin',
    canMatch: [() => inject(AccountService).admin$],
    loadChildren: () => import('./admin/admin.routes').then((m) => m.adminRoutes),
  },
  {
    path: 'style-guide',
    title: 'Style guide · Breaking B',
    canMatch: [() => isDevMode()],
    loadComponent: () => import('./pages/style-guide').then((m) => m.StyleGuide),
  },
  {
    path: '**',
    title: 'Not found · Breaking B',
    loadComponent: () => import('./pages/not-found').then((m) => m.NotFound),
  },
];
