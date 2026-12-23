import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { drawWhole } from '../shell/draw';

/** Administration's screens (ADM-01 to ADM-08), for Admins in this web app only. */
@Component({
  selector: 'app-admin-layout',
  imports: [RouterLink, RouterLinkActive, RouterOutlet],
  template: `
    <p class="section-intro">
      Administration keeps Medicare’s data up to date and controls who can use Breaking B, and how.
      Not sure where to go? Start with <a routerLink="/admin/status">Status</a>: it lists anything
      that needs you.
    </p>
    <nav aria-label="Administration">
      <ul class="tabs">
        @for (link of links; track link.path) {
          <li>
            <a
              [routerLink]="link.path"
              routerLinkActive
              ariaCurrentWhenActive="page"
              [routerLinkActiveOptions]="{ exact: true }"
              >{{ link.text }}</a
            >
          </li>
        }
      </ul>
    </nav>
    <router-outlet (activate)="draw()" />
  `,
})
export class AdminLayout {
  protected readonly draw = drawWhole();
  protected readonly links = [
    { path: '/admin/status', text: 'Status' },
    { path: '/admin/releases', text: 'Releases' },
    { path: '/admin/sources', text: 'Sources' },
    { path: '/admin/documents', text: 'Documents' },
    { path: '/admin/licenses', text: 'Licenses' },
    { path: '/admin/cpt', text: 'CPT content' },
    { path: '/admin/settings', text: 'Settings' },
    { path: '/admin/webhooks', text: 'Webhooks' },
    { path: '/admin/roles', text: 'Roles' },
    { path: '/admin/audit', text: 'Audit log' },
  ];
}
