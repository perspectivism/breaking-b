import { Component, inject, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { AdminApi } from './admin-api';
import { when } from '../shared/when';

/**
 * The Roles screen (ADM-07): who holds which app role, read from Microsoft Entra ID. Roles are changed in Entra's
 * enterprise application, never here.
 */
@Component({
  selector: 'app-roles-page',
  imports: [Status],
  styleUrl: './admin.scss',
  template: `
    <h1>Roles</h1>
    <p class="intro">
      Who can price claims and who can administer Breaking B. Come here to check someone’s access.
    </p>
    <p class="hint">
      Who holds which role, as Microsoft Entra ID lists it. Breaking B never changes them: assign or
      remove roles in the
      <a href="https://entra.microsoft.com" rel="noopener noreferrer" target="_blank"
        >Microsoft Entra admin center</a
      >, under Entra ID, Enterprise apps, All applications, then Breaking B's application and Users
      and groups.
    </p>
    @if (roles()?.applicationId; as id) {
      <p class="hint">
        Search for its application ID: <span class="mono">{{ id }}</span>
      </p>
    }
    @if (roles(); as r) {
      @if (r.unavailable) {
        <p>
          <app-status kind="caution">{{ r.unavailable }}</app-status>
        </p>
      } @else {
        <div class="scroll" tabindex="0" role="region" aria-label="Role holders">
          <table>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Role</th>
                <th scope="col">Assigned as</th>
              </tr>
            </thead>
            <tbody>
              @for (h of r.holders; track h.principalId + h.role) {
                <tr>
                  <th scope="row">{{ h.name }}</th>
                  <td>{{ h.role }}</td>
                  <td>{{ h.assignedAs }}</td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="3">No one holds a role.</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <p class="hint">Read {{ when(r.readAt) }}; kept for 5 minutes.</p>
      }
    } @else if (failed()) {
      <p role="alert"><app-status kind="critical">The roles could not be read.</app-status></p>
    } @else {
      <p class="hint">Reading roles…</p>
    }
  `,
})
export class RolesPage {
  protected readonly when = when;
  protected readonly roles = signal<Schemas['RoleList'] | null>(null);
  protected readonly failed = signal(false);

  constructor() {
    inject(AdminApi)
      .roles()
      .subscribe({
        next: (r) => {
          this.roles.set(r);
        },
        error: () => {
          this.failed.set(true);
        },
      });
  }
}
