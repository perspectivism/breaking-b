import { inject, isDevMode } from '@angular/core';
import { Routes } from '@angular/router';
import { AccountService } from './core/account';

export const routes: Routes = [
  {
    path: '',
    title: 'Breaking B',
    loadComponent: () => import('./worksheet/worksheet-page').then((m) => m.WorksheetPage),
  },
  {
    path: 'about',
    title: 'About · Breaking B',
    loadComponent: () => import('./pages/about').then((m) => m.About),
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
