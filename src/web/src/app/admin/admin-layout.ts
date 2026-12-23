import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';

/** Administration's screens (ADM-01 to ADM-08), for Admins in this web app only. */
@Component({
  selector: 'app-admin-layout',
  imports: [RouterLink, RouterLinkActive, RouterOutlet],
  template: `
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
    <router-outlet />
  `,
})
export class AdminLayout {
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
