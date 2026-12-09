import { isDevMode } from '@angular/core';
import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    title: 'Breaking B',
    loadComponent: () => import('./worksheet/worksheet-page').then((m) => m.WorksheetPage),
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
