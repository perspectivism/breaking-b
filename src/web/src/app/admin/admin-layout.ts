import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import type { IsActiveMatchOptions } from '@angular/router';
import { drawWhole } from '../shell/draw';

/** Administration's screens (ADM-01 to ADM-08), for Admins in this web app only. */
@Component({
  selector: 'app-admin-layout',
  imports: [RouterLink, RouterLinkActive, RouterOutlet],
  styleUrl: './admin-layout.scss',
  template: `
    <p class="section-intro screen-only">
      Administration keeps Medicare’s data up to date and holds the settings for everyone here. Not
      sure where to go? Start with <a routerLink="/admin/status">Status</a>: it lists anything that
      needs you.
    </p>
    <nav class="screen-only" aria-label="Administration">
      <ul class="groups">
        @for (group of groups; track group.id) {
          <li>
            <span class="group" [id]="group.id">{{ group.text }}</span>
            <ul class="tabs" [attr.aria-labelledby]="group.id">
              @for (link of group.links; track link.path) {
                <li>
                  <a
                    [routerLink]="link.path"
                    routerLinkActive
                    ariaCurrentWhenActive="page"
                    [routerLinkActiveOptions]="samePage"
                    >{{ link.text }}</a
                  >
                </li>
              }
            </ul>
          </li>
        }
      </ul>
    </nav>
    <router-outlet (activate)="draw()" />
  `,
})
export class AdminLayout {
  protected readonly draw = drawWhole();
  /** The page is the current one also when a link asked it for a row or a list, such as `?open=ai`. */
  protected readonly samePage: IsActiveMatchOptions = {
    paths: 'exact',
    queryParams: 'ignored',
    matrixParams: 'ignored',
    fragment: 'ignored',
  };
  protected readonly groups = [
    {
      id: 'menu-overview',
      text: 'Overview',
      links: [{ path: '/admin/status', text: 'Status' }],
    },
    {
      id: 'menu-data',
      text: 'Medicare data',
      links: [
        { path: '/admin/releases', text: 'Releases' },
        { path: '/admin/sources', text: 'Sources' },
        { path: '/admin/documents', text: 'Documents' },
      ],
    },
    {
      id: 'menu-licenses',
      text: 'Licenses',
      links: [
        { path: '/admin/licenses', text: 'Licenses' },
        { path: '/admin/cpt', text: 'CPT content' },
      ],
    },
    {
      id: 'menu-system',
      text: 'System',
      links: [
        { path: '/admin/settings', text: 'Settings' },
        { path: '/admin/webhooks', text: 'Webhooks' },
        { path: '/admin/roles', text: 'Roles' },
        { path: '/admin/audit', text: 'Audit log' },
      ],
    },
  ];
}
