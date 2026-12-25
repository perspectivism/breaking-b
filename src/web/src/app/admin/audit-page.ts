import { Component, ElementRef, inject, signal, viewChildren } from '@angular/core';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { AdminApi } from './admin-api';
import { AccountService } from '../core/account';
import { afterLayout, bringIntoView } from '../shared/bring-into-view';
import { when } from '../shared/when';
import { changesOf, named, subjectOf } from './audit-words';

/**
 * The audit log (ADM-08): every Admin action, newest first, with who did it and each value as it was and is now, in
 * words. The account's ID and the values as recorded are in each entry's full record.
 */
@Component({
  selector: 'app-audit-page',
  imports: [Status],
  styleUrl: './admin.scss',
  styles: `
    .changes {
      margin: 0;
      padding: 0;
      list-style: none;
    }
  `,
  template: `
    <h1>Audit log</h1>
    <p class="intro">
      Who changed what, and when: settings, licenses, payment lists and decisions about releases.
      Come here to trace a change or to answer an auditor.
    </p>
    <div class="field">
      <label for="audit-action">Action</label>
      <select id="audit-action" (change)="filter($any($event.target).value)">
        <option value="">All</option>
        @for (a of actions(); track a) {
          <option [value]="a" [selected]="a === action()">{{ named(a) }}</option>
        }
      </select>
    </div>
    @if (failed()) {
      <p role="alert"><app-status kind="critical">The audit log could not be read.</app-status></p>
    }
    <div class="scroll cards" tabindex="0" role="region" aria-label="Audit log">
      <table role="table">
        <thead role="rowgroup">
          <tr role="row">
            <th role="columnheader" scope="col">What</th>
            <th role="columnheader" scope="col">Who</th>
            <th role="columnheader" scope="col">When</th>
            <th role="columnheader" scope="col">What changed</th>
          </tr>
        </thead>
        <tbody role="rowgroup">
          @for (e of entries(); track e.id) {
            @let list = changesOf(e.oldValue, e.newValue);
            <tr role="row">
              <th #name role="rowheader" scope="row" data-label="What" tabindex="-1">
                {{ named(e.action) }}
                @if (subjectOf(e.subject); as subject) {
                  <div class="hint">{{ subject }}</div>
                }
              </th>
              <td role="cell" data-label="Who">
                {{ named(account.who(e.actor)) }}
                @if (account.who(e.actor) !== 'you') {
                  <div class="hint mono">{{ e.actor }}</div>
                }
              </td>
              <td role="cell" data-label="When">{{ when(e.at) }}</td>
              <td role="cell" data-label="What changed">
                @if (list.length > 0) {
                  <ul class="changes">
                    @for (c of list; track c.name) {
                      <li>
                        {{ c.name }}:
                        @if (c.was !== 'nothing') {
                          <s>{{ c.was }}</s>
                          <span aria-hidden="true"> → </span>
                          <span class="visually-hidden"> changed to </span>
                        }
                        <strong>{{ c.now }}</strong>
                      </li>
                    }
                  </ul>
                }
                <details>
                  <summary>Full record</summary>
                  <p class="hint">
                    Account ID <span class="mono">{{ e.actor }}</span>
                  </p>
                  <p class="hint">
                    Subject <span class="mono">{{ e.subject }}</span>
                  </p>
                  @if (e.oldValue !== null || e.newValue !== null) {
                    <pre>{{ json(e.oldValue) }}</pre>
                    <pre>{{ json(e.newValue) }}</pre>
                  }
                </details>
              </td>
            </tr>
          } @empty {
            <tr role="row">
              <td role="cell" colspan="4">No actions yet.</td>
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
  protected readonly named = named;
  protected readonly changesOf = changesOf;
  protected readonly subjectOf = subjectOf;
  protected readonly account = inject(AccountService);
  private readonly api = inject(AdminApi);
  protected readonly entries = signal<readonly Schemas['AuditEntry'][]>([]);
  protected readonly actions = signal<readonly string[]>([]);
  protected readonly action = signal('');
  protected readonly next = signal<string | null>(null);
  protected readonly failed = signal(false);
  private readonly names = viewChildren<ElementRef<HTMLElement>>('name');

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
        // Older goes away with the last page, so the keyboard goes on from the first entry it brought.
        if (before !== undefined && r.next === null) {
          const first = this.entries().length - r.entries.length;
          afterLayout(() => {
            bringIntoView(this.names()[first]?.nativeElement);
          });
        }
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }
}
