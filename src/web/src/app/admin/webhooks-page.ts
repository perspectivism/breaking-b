import { Component, inject, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { focusLater } from '../shared/focus-later';
import { AccountService } from '../core/account';
import { Said } from '../shared/said';
import { ReadFailed } from '../shared/read-failed';
import { AdminApi, refusal } from './admin-api';
import { when } from '../shared/when';
import { FieldChecks, webhookProblem } from '../shared/field-checks';

/**
 * The Webhooks screen (ADR 0017): where notices about data go. An address is shown by its host only once saved,
 * since it may hold a secret, and must be a public https:// address.
 */
@Component({
  selector: 'app-webhooks-page',
  imports: [ReadFailed],
  styleUrl: './admin.scss',
  template: `
    <h1 id="webhooks-title" tabindex="-1">Webhooks</h1>
    <p class="intro">
      Optional. Have Breaking B send a message to another system, such as your ticketing tool, when
      Medicare’s data needs attention, so nobody has to keep checking here.
    </p>
    <p class="hint">
      Notices about data, such as a held release, are sent to each address. They name the dataset
      and link here; they never carry prices, people or uploads.
    </p>
    <div class="field screen-only">
      <label for="webhook-address"
        >Add an address (https:// on port 443, reachable from the internet)</label
      >
      <input
        id="webhook-address"
        type="url"
        autocomplete="off"
        [value]="address()"
        [attr.aria-invalid]="checks.error('webhook-address') ? true : null"
        [attr.aria-describedby]="checks.describedBy('webhook-address')"
        (input)="address.set($any($event.target).value); checks.typed('webhook-address')"
        (blur)="checks.leave('webhook-address')"
        (keydown.enter)="add()"
      />
      @if (checks.error('webhook-address'); as message) {
        <p class="error" id="webhook-address-error">{{ message }}</p>
      }
    </div>
    <button type="button" class="primary" (click)="add()">Add</button>
    <p role="status" class="hint">{{ said.at('add') }}</p>
    @if (failed()) {
      <app-read-failed
        text="The webhooks could not be read."
        heading="webhooks-title"
        (again)="read()"
      />
    }
    <h2>Addresses</h2>
    <p role="status" class="hint" id="webhooks-said" tabindex="-1">{{ said.at('list') }}</p>
    @for (w of webhooks(); track w.id) {
      <div class="card">
        <p class="mono">{{ w.address }}</p>
        <p class="hint">Added by {{ account.who(w.createdBy) }} on {{ when(w.createdAt) }}</p>
        <div class="actions">
          <button type="button" (click)="test(w)">Send a test</button>
          <button type="button" (click)="remove(w)">Remove</button>
        </div>
        <p role="status" class="hint">{{ said.at(w.id) }}</p>
      </div>
    } @empty {
      <p class="hint">None. Notices are shown on the Status page only.</p>
    }
  `,
})
export class WebhooksPage {
  protected readonly when = when;
  private readonly api = inject(AdminApi);
  protected readonly webhooks = signal<readonly Schemas['Webhook'][]>([]);
  protected readonly address = signal('');
  /** Each action's message, beside its button. */
  protected readonly said = new Said();
  protected readonly account = inject(AccountService);
  protected readonly failed = signal(false);

  constructor() {
    this.read();
  }

  read(): void {
    this.failed.set(false);
    this.api.webhooks().subscribe({
      next: (r) => {
        this.webhooks.set(r.webhooks);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  /** Set while Add is pressed: only then is an empty address an error. */
  private adding = false;

  /** The address is checked when the field is left or Add is pressed (DSN-09); the server checks it again. */
  protected readonly checks = new FieldChecks(() => {
    const address = this.address().trim();
    if (address === '') {
      return this.adding ? 'Enter an https:// address.' : null;
    }
    return webhookProblem(address);
  });

  protected add(): void {
    this.adding = true;
    const right = this.checks.all(['webhook-address']);
    this.adding = false;
    if (!right) {
      return;
    }
    this.api.addWebhook(this.address().trim()).subscribe({
      next: (r) => {
        this.webhooks.set(r.webhooks);
        this.address.set('');
        this.said.set('add', 'Added.');
      },
      error: (error: unknown) => {
        this.said.set('add', refusal(error));
      },
    });
  }

  protected test(webhook: Schemas['Webhook']): void {
    this.said.set(webhook.id, 'Sending a test…');
    this.api.testWebhook(webhook.id).subscribe({
      next: (r) => {
        this.said.set(webhook.id, `${r.delivered ? 'Delivered' : 'Not delivered'}. ${r.outcome}`);
      },
      error: (error: unknown) => {
        this.said.set(webhook.id, refusal(error));
      },
    });
  }

  protected remove(webhook: Schemas['Webhook']): void {
    this.api.removeWebhook(webhook.id).subscribe({
      next: (r) => {
        this.webhooks.set(r.webhooks);
        this.said.set('list', `${webhook.address}: removed.`);
        focusLater('webhooks-said');
      },
      error: (error: unknown) => {
        this.said.set(webhook.id, refusal(error));
      },
    });
  }
}
