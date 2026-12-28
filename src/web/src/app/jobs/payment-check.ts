import { Component, inject, signal } from '@angular/core';
import { Patience } from '../api/patience';
import { bringIntoView } from '../shared/bring-into-view';
import { focusLater } from '../shared/focus-later';
import { Status } from '../shared/status';
import {
  carriesFiles,
  claimNames,
  droppedFiles,
  leftBox,
  offered,
  paymentNames,
  performanceYears,
  qualifyingChoices,
} from './claim-files';
import { ClaimUpload } from './claim-upload';
import { type Chosen, PaymentFiles } from './payment-files';

/**
 * Check what Medicare paid (RCN-01): the claims sent and the payment that answers them, added together once the payment
 * arrives. The claim files become one job, so an 835 that covers several is compared in one report; with nothing in them
 * to correct first, the job is priced at once.
 */
@Component({
  selector: 'app-payment-check',
  imports: [Status],
  styleUrls: ['./jobs.scss', './drop.scss'],
  template: `
    <section
      class="drop choice-card"
      [class.over]="over()"
      aria-labelledby="check-payments"
      (dragover)="dragOver($event)"
      (dragleave)="dragLeft($event)"
      (drop)="dropped($event)"
    >
      <p class="let-go" aria-hidden="true"><span>Let go to add these files</span></p>
      <h2 id="check-payments" tabindex="-1">Check what Medicare paid</h2>
      <p>
        Use this when a payment arrives. Add both kinds of file below to compare what Medicare paid
        with the estimate, line by line. You don’t need to estimate the claims first. Lines that
        were denied, or paid less or more than estimated, are listed with the largest differences
        first.
      </p>
      <ol class="needs">
        @for (part of parts; track part.id) {
          <li>
            <h3 [id]="part.id">{{ part.title }}</h3>
            <p class="hint">{{ part.hint }}</p>
            @if (check.files(part.payments); as list) {
              @if (list.length > 0) {
                <ul class="chosen" [attr.aria-labelledby]="part.id">
                  @for (c of list; track c.file) {
                    <li>
                      <span>{{ check.name(c) }}</span>
                      <button type="button" class="link" [disabled]="sending()" (click)="remove(c)">
                        Remove<span class="visually-hidden"> {{ check.name(c) }}</span>
                      </button>
                    </li>
                  }
                </ul>
              }
            }
            <input
              #picker
              hidden
              type="file"
              multiple
              [attr.accept]="part.names"
              (change)="picked($event)"
            />
            <button
              type="button"
              [id]="part.id + '-add'"
              [disabled]="sending()"
              (click)="picker.click()"
            >
              {{ check.files(part.payments).length > 0 ? part.more : part.add }}
            </button>
          </li>
        }
        <li>
          <h3 id="check-qp">
            Are the clinicians qualifying Alternative Payment Model (APM) participants?
          </h3>
          <p class="hint" id="check-qp-hint">
            Optional. From 2026, Medicare pays them a higher rate for physician services, and the
            files don’t say. Not sure, or only some are? Leave Not known: a line that depends on it
            is marked Needs review, and you can still answer then.
          </p>
          <p class="hint">
            <a
              href="https://qpp.cms.gov/participation-lookup"
              rel="noopener noreferrer"
              target="_blank"
              >Look up an NPI on CMS’s site</a
            >, for the performance year two years before the service: {{ years }}.
          </p>
          <select
            aria-labelledby="check-qp"
            aria-describedby="check-qp-hint"
            [disabled]="sending()"
            (change)="check.choose($any($event.target).value)"
          >
            @for (choice of qualifying; track choice.value) {
              <option [value]="choice.value" [selected]="choice.value === check.qpStatus()">
                {{ choice.name }}
              </option>
            }
          </select>
        </li>
      </ol>
      <div class="actions">
        <button
          type="button"
          class="primary"
          [disabled]="sending() !== null || other()"
          (click)="check.compare()"
        >
          Compare payments
        </button>
        @if (sending(); as text) {
          <span role="status">{{
            starting()
              ? 'Breaking B is still starting. It reads your files as soon as it is ready…'
              : text
          }}</span>
        } @else if (other()) {
          <span class="hint">Your claim file is being added first</span>
        } @else if (check.chosen().length === 0) {
          <span class="hint">or drop all the files here, and Breaking B sorts them</span>
        }
      </div>
      @if (check.problem(); as text) {
        <p role="alert" id="check-problem" tabindex="-1">
          <app-status kind="critical">{{ text }}</app-status>
        </p>
      }
    </section>
  `,
})
export class PaymentCheck {
  protected readonly parts = [
    {
      id: 'claims-sent',
      payments: false,
      names: offered(claimNames),
      title: 'The claims you sent (837)',
      hint: 'Add every claim file that has claims in this payment. Breaking B prices those claims, then compares the result with what Medicare paid.',
      add: 'Add claim files',
      more: 'Add another claim file',
    },
    {
      id: 'payment-received',
      payments: true,
      names: offered(paymentNames),
      title: 'What Medicare paid (835)',
      hint: 'The electronic remittance advice (ERA), from Medicare or your clearinghouse.',
      add: 'Add payment file',
      more: 'Add another payment file',
    },
  ] as const;

  protected readonly check = inject(PaymentFiles);
  /** The claim file of the box beside it, added first: a job opens when each is in. */
  protected readonly other = inject(ClaimUpload).sending;
  protected readonly qualifying = qualifyingChoices;
  protected readonly years = performanceYears();
  protected readonly over = signal(false);
  protected readonly sending = this.check.sending;
  protected readonly starting = inject(Patience).starting;

  protected dragOver(event: DragEvent): void {
    if (carriesFiles(event)) {
      event.preventDefault();
      this.over.set(true);
    }
  }

  protected dragLeft(event: DragEvent): void {
    if (leftBox(event)) {
      this.over.set(false);
    }
  }

  protected dropped(event: DragEvent): void {
    event.preventDefault();
    this.over.set(false);
    const { files, folders } = droppedFiles(event.dataTransfer);
    void this.check.add(files, folders);
  }

  protected picked(event: Event): void {
    const input = event.target as HTMLInputElement;
    const files = [...(input.files ?? [])];
    input.value = '';
    void this.check.add(files);
  }

  protected remove(gone: Chosen): void {
    this.check.remove(gone);
    focusLater(gone.kind === '835' ? 'payment-received-add' : 'claims-sent-add');
  }

  /** Files dropped for an estimate that include a payment: they belong here, so they go here. */
  async take(files: readonly File[]): Promise<void> {
    await this.check.add(files);
    bringIntoView(document.getElementById('check-payments'), 'start');
  }
}
