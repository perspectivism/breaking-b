import { Component, inject, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { AdminApi } from './admin-api';
import { when } from '../shared/when';

/** The audit log (ADM-08): every Admin action, newest first, with who and the old and new values. */
@Component({
  selector: 'app-audit-page',
  imports: [Status],
  styleUrl: './admin.scss',
  template: `
    <h1>Audit log</h1>
    <div class="field">
      <label for="audit-action">Action</label>
      <select id="audit-action" (change)="filter($any($event.target).value)">
        <option value="">All</option>
        @for (a of actions(); track a) {
          <option [value]="a" [selected]="a === action()">{{ a }}</option>
        }
      </select>
    </div>
    @if (failed()) {
      <p role="alert"><app-status kind="critical">The audit log could not be read.</app-status></p>
    }
    <div class="scroll" tabindex="0" role="region" aria-label="Audit log">
      <table>
        <thead>
          <tr>
            <th scope="col">When</th>
            <th scope="col">Who</th>
            <th scope="col">Action</th>
            <th scope="col">Change</th>
          </tr>
        </thead>
        <tbody>
          @for (e of entries(); track e.id) {
            <tr>
              <td>{{ when(e.at) }}</td>
              <td class="mono">{{ e.actor }}</td>
              <th scope="row">
                {{ e.action }}
                <div class="hint">{{ e.subject }}</div>
              </th>
              <td>
                @if (e.oldValue !== null || e.newValue !== null) {
                  <details>
                    <summary>Values</summary>
                    <pre>{{ json(e.oldValue) }}</pre>
                    <pre>{{ json(e.newValue) }}</pre>
                  </details>
                }
              </td>
            </tr>
          } @empty {
            <tr>
              <td colspan="4">No actions yet.</td>
            </tr>
          }
        </tbody>
      </table>
    </div>
    @if (next(); as before) {
      <button type="button" (click)="more(before)">Older</button>
    }
  `,
})
export class AuditPage {
  protected readonly when = when;
  private readonly api = inject(AdminApi);
  protected readonly entries = signal<readonly Schemas['AuditEntry'][]>([]);
  protected readonly actions = signal<readonly string[]>([]);
  protected readonly action = signal('');
  protected readonly next = signal<string | null>(null);
  protected readonly failed = signal(false);

  constructor() {
    this.read(undefined);
  }

  protected filter(action: string): void {
    this.action.set(action);
    this.entries.set([]);
    this.read(undefined);
  }

  protected more(before: string): void {
    this.read(before);
  }

  protected json(value: unknown): string {
    return value === null || value === undefined ? '(none)' : JSON.stringify(value, null, 2);
  }

  private read(before: string | undefined): void {
    this.failed.set(false);
    this.api.audit({ action: this.action(), before }).subscribe({
      next: (r) => {
        this.entries.update((e) => [...e, ...r.entries]);
        this.actions.set(r.actions);
        this.next.set(r.next === null ? null : String(r.next));
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }
}
