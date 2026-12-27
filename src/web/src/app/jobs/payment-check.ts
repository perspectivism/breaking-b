import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { Patience } from '../api/patience';
import { bringIntoView } from '../shared/bring-into-view';
import { jobMostBytes, mostPayments } from '../shared/field-checks';
import { focusLater } from '../shared/focus-later';
import { Status } from '../shared/status';
import {
  type FileKind,
  carriesFiles,
  claimNames,
  distinctNames,
  droppedFiles,
  leftBox,
  fileKind,
  namedProblem,
  offered,
  paymentNames,
  qualifyingChoices,
  sameBytes,
} from './claim-files';
import { JobsApi } from './jobs-api';

/** A file chosen, with what it is. */
interface Chosen {
  readonly file: File;
  readonly kind: FileKind;
}

/**
 * Check what Medicare paid (RCN-01): the claims sent and the payment that answers them, added together once the payment
 * arrives. The claim files become one job, so an 835 that covers several is compared in one report; with nothing in them
 * to correct first, the job is priced at once.
 */
@Component({
  selector: 'app-payment-check',
  host: { '(window:pagehide)': 'closing()' },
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
            @if (files(part.payments); as list) {
              @if (list.length > 0) {
                <ul class="chosen" [attr.aria-labelledby]="part.id">
                  @for (c of list; track c.file) {
                    <li>
                      <span>{{ name(c) }}</span>
                      <button type="button" class="link" [disabled]="sending()" (click)="remove(c)">
                        Remove<span class="visually-hidden"> {{ name(c) }}</span>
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
              {{ files(part.payments).length > 0 ? part.more : part.add }}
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
            >, for the performance year two years before the service: 2024 for 2026.
          </p>
          <select
            aria-labelledby="check-qp"
            aria-describedby="check-qp-hint"
            [disabled]="sending()"
            (change)="choose($any($event.target).value)"
          >
            @for (choice of qualifying; track choice.value) {
              <option [value]="choice.value">{{ choice.name }}</option>
            }
          </select>
        </li>
      </ol>
      <div class="actions">
        <button type="button" class="primary" [disabled]="sending()" (click)="compare()">
          Compare payments
        </button>
        @if (sending(); as text) {
          <span role="status">{{
            starting()
              ? 'Breaking B is still starting. It reads your files as soon as it is ready…'
              : text
          }}</span>
        } @else if (chosen().length === 0) {
          <span class="hint">or drop all the files here, and Breaking B sorts them</span>
        }
      </div>
      @if (problem(); as text) {
        <p role="alert" id="check-problem" tabindex="-1">
          <app-status kind="critical">{{ text }}</app-status>
        </p>
      }
    </section>
  `,
})
export class PaymentCheck {
  private readonly api = inject(JobsApi);
  private readonly router = inject(Router);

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

  protected readonly chosen = signal<readonly Chosen[]>([]);
  protected readonly qualifying = qualifyingChoices;
  /** Whether the clinicians are qualifying APM participants (ADJ-10): qp, notQp, or empty while it is not known. */
  private qpStatus = '';
  protected readonly over = signal(false);
  protected readonly sending = signal<string | null>(null);
  protected readonly starting = inject(Patience).starting;
  protected readonly problem = signal<string | null>(null);

  // The claim files' key: the same files sent again are the same job (API-03), so a payment that was refused can be
  // replaced without adding the claims twice.
  private key = crypto.randomUUID();
  private job: string | null = null;
  private left = false;

  constructor() {
    // Left without a comparison, the job made from the claims is of no use to anyone. While files are still being sent
    // it goes on: the payment check is then in the list of jobs, or, if a file is refused, deleted there.
    inject(DestroyRef).onDestroy(() => {
      this.left = true;
      if (this.sending() === null) {
        this.discard();
      }
    });
  }

  private discard(closing = false): void {
    if (this.job !== null) {
      this.api.delete(this.job, closing).subscribe({ error: () => undefined });
      this.job = null;
    }
  }

  /**
   * The tab is closed or reloaded: whatever is still being sent stops with it, so a job left would be half a check. A
   * page the browser brings back starts a job of its own.
   */
  protected closing(): void {
    this.key = crypto.randomUUID();
    this.discard(true);
  }

  /** A file's name, with a number where another file has the same one. */
  protected name(chosen: Chosen): string {
    const all = this.chosen();
    return distinctNames(all.map((c) => c.file.name))[all.indexOf(chosen)] ?? chosen.file.name;
  }

  protected files(payments: boolean): readonly Chosen[] {
    return this.chosen().filter((c) => (c.kind === '835') === payments);
  }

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
    void this.add(files, folders);
  }

  protected picked(event: Event): void {
    const input = event.target as HTMLInputElement;
    const files = [...(input.files ?? [])];
    input.value = '';
    void this.add(files);
  }

  /** Files dropped for an estimate that include a payment: they belong here, so they go here. */
  async take(files: readonly File[]): Promise<void> {
    await this.add(files);
    bringIntoView(document.getElementById('check-payments'), 'start');
  }

  /** Each file goes to the part its content says, wherever it was dropped or chosen. */
  private async add(files: readonly File[], folders: string | null = null): Promise<void> {
    if ((files.length === 0 && folders === null) || this.sending() !== null) {
      return;
    }
    this.problem.set(null);
    const problems = folders === null ? [] : [folders];
    const list = [...this.chosen()];
    for (const file of files) {
      let kind: FileKind;
      try {
        kind = await fileKind(file);
      } catch {
        problems.push(
          `${file.name} could not be read. Check that it is still there, then add it again.`,
        );
        continue;
      }
      if (kind === 'other') {
        problems.push(
          `${file.name} is not an 837 claim file or an 835 payment file, so it cannot be compared.`,
        );
        continue;
      }
      const twice = await Promise.all(list.map((c) => sameBytes(c.file, file)));
      if (twice.includes(true)) {
        problems.push(
          `${file.name} is the same file as one already here, so it was not added again.`,
        );
        continue;
      }
      list.push({ file, kind });
    }
    this.change(list);
    if (problems.length > 0) {
      this.problem.set(problems.join(' '));
    }
  }

  protected remove(gone: Chosen): void {
    this.problem.set(null);
    this.change(this.chosen().filter((c) => c !== gone));
    focusLater(gone.kind === '835' ? 'payment-received-add' : 'claims-sent-add');
  }

  /** The claims are priced by the answer, so another one is another job. */
  protected choose(status: string): void {
    this.qpStatus = status;
    this.key = crypto.randomUUID();
    this.discard();
  }

  /** Other claims are another job; the one already made from the claims before is deleted. */
  private change(list: readonly Chosen[]): void {
    const claims = (all: readonly Chosen[]) => all.filter((c) => c.kind !== '835');
    const [was, now] = [claims(this.chosen()), claims(list)];
    if (was.length !== now.length || was.some((c, i) => c !== now[i])) {
      this.key = crypto.randomUUID();
      this.discard();
    }
    this.chosen.set(list);
  }

  /** What keeps the files from being compared, before any of them is sent; null when nothing does. */
  private missing(): string | null {
    const [claims, payments] = [this.files(false), this.files(true)];
    const bytes = claims.reduce((sum, c) => sum + c.file.size, 0);
    const large = payments.find((c) => c.file.size > jobMostBytes);
    if (claims.length === 0 && payments.length === 0) {
      return 'Add the claims you sent and the payment file that answers them.';
    }
    if (claims.length === 0) {
      return 'Add the claim files this payment answers, too.';
    }
    if (payments.length === 0) {
      return 'Add the payment file (835), too. No payment yet? Estimate the claims instead, on this page.';
    }
    if (new Set(claims.map((c) => c.kind)).size > 1) {
      return 'Compare professional (837P) and institutional (837I) claims one kind at a time: remove the files of one kind.';
    }
    if (bytes > jobMostBytes) {
      return 'The claim files come to more than 100 MB. Compare them in smaller groups.';
    }
    if (large) {
      return `${this.name(large)} is larger than 100 MB, the most a payment file can be.`;
    }
    return payments.length > mostPayments
      ? `Compare at most ${String(mostPayments)} payment files at a time.`
      : null;
  }

  protected async compare(): Promise<void> {
    if (this.sending() !== null) {
      return;
    }
    const missing = this.missing();
    this.problem.set(missing);
    if (missing !== null) {
      this.toProblem();
      return;
    }
    const claims = this.files(false).map((c) => c.file);
    const names = this.files(false).map((c) => this.name(c));
    let job: Schemas['JobBody'];
    this.sending.set('Reading the claims…');
    try {
      job = await firstValueFrom(this.api.upload(claims, false, this.key, this.qpStatus));
      this.job = job.id;
    } catch (error) {
      const said = detail(error);
      // The file's name and problem are shown here, so the refused job is not left in the list to wonder about.
      const failed =
        error instanceof HttpErrorResponse ? (error.error as { job?: unknown } | null)?.job : null;
      if (typeof failed === 'string') {
        this.api.delete(failed).subscribe({ error: () => undefined });
      }
      this.fail(
        said === null
          ? 'The claims could not be added. Check your connection, then choose Compare payments again.'
          : refused(error)
            ? namedProblem(said, names)
            : said,
      );
      return;
    }
    for (const payment of this.files(true)) {
      this.sending.set('Reading the payment…');
      try {
        await firstValueFrom(this.api.attach(job.id, payment.file));
      } catch (error) {
        const said = detail(error);
        this.fail(
          said === null
            ? `${this.name(payment)} could not be added. Check your connection, then choose Compare payments again.`
            : `${this.name(payment)}: ${said}`,
        );
        return;
      }
    }
    // With a line to correct, or a hospital's CCN to confirm, the job waits for the person; else it is priced now.
    if (
      job.state === 'review' &&
      job.format === '837p' &&
      Number(job.progress.claimsFlagged) === 0
    ) {
      try {
        await firstValueFrom(this.api.review(job.id, { claims: null, priceAll: true }));
      } catch {
        // The job's own page offers it again.
      }
    }
    this.job = null;
    if (!this.left) {
      await this.router.navigate(['/jobs', job.id]);
    }
  }

  private fail(text: string): void {
    this.sending.set(null);
    if (this.left) {
      this.discard();
      return;
    }
    this.problem.set(text);
    this.toProblem();
  }

  private toProblem(): void {
    setTimeout(() => {
      bringIntoView(document.getElementById('check-problem'), 'nearest');
    });
  }
}

/** Whether the server read the file and refused what is in it. */
function refused(error: unknown): boolean {
  return error instanceof HttpErrorResponse && error.status === 422;
}

/** What the server said, or null when it did not answer. */
function detail(error: unknown): string | null {
  const said =
    error instanceof HttpErrorResponse && error.status > 0
      ? (error.error as { detail?: unknown } | null)?.detail
      : null;
  return typeof said === 'string' ? said : null;
}
