import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal, viewChild } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { jobMostBytes, sizeProblem } from '../shared/field-checks';
import { focusLater } from '../shared/focus-later';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { when } from '../shared/when';
import { fileKind } from './claim-files';
import { JobsApi } from './jobs-api';
import { jobName, stateKind, stateName } from './job-view';
import { PaymentCheck } from './payment-check';

const tooLarge = 'Upload at most 100 MB; split a larger file into several jobs.';

/**
 * Bulk jobs (BULK-01): a CSV batch, an 837P file or an 837I outpatient file is added with Choose file or by drag and
 * drop, never pasted, and read once as it streams; a payment is checked against the claims it answers (RCN-01). Each
 * person sees only their own jobs (BULK-06).
 */
@Component({
  selector: 'app-jobs-page',
  imports: [PaymentCheck, ReadFailed, RouterLink, Status],
  styleUrl: './jobs.scss',
  template: `
    <h1>Bulk jobs</h1>
    <p class="intro">
      Work through a whole file of claims at once: before you bill, to see what Medicare should pay;
      or after a payment arrives, to see where it differs from what was estimated.
    </p>

    <div class="choices">
      <section
        class="drop choice-card"
        [class.over]="over()"
        aria-labelledby="add-file"
        (dragover)="dragOver($event)"
        (dragleave)="over.set(false)"
        (drop)="dropped($event)"
      >
        <h2 id="add-file" tabindex="-1">Estimate what Medicare should pay</h2>
        <p>
          Add a claim file. For every line you get the allowed amount, Medicare's payment and the
          patient's share. Claims with something missing are listed first, so you can fix them.
        </p>
        <p class="hint">
          A CSV, 837P (professional) or 837I (hospital outpatient) file, up to 100 MB and 50,000
          claims.
        </p>
        <label class="check">
          <input
            type="checkbox"
            aria-describedby="earlier-hint"
            [checked]="provisional()"
            (change)="toggleProvisional($event)"
          />
          Use earlier rates for dates that have none yet
        </label>
        <p class="hint under-check" id="earlier-hint">
          Medicare may not have published rates for recent dates yet. Checked: those lines are
          estimated with the latest earlier rates, and say so. Not checked: they get no estimate.
        </p>
        <div class="actions">
          <input
            #picker
            hidden
            type="file"
            multiple
            accept=".csv,.txt,.835,.837,.x12,.edi,text/csv,text/plain"
            (change)="picked($event)"
          />
          <button type="button" class="primary" [disabled]="sending()" (click)="picker.click()">
            Choose claim file
          </button>
          @if (!sending()) {
            <span class="hint">or drop it here</span>
          }
          @if (sending()) {
            <span role="status">Reading the file…</span>
          }
        </div>
        @if (failure(); as text) {
          <p role="alert">
            <app-status kind="critical">{{ text }}</app-status>
            @if (retry()) {
              <button type="button" (click)="sendAgain()">Try again</button>
            }
          </p>
        }
      </section>

      <app-payment-check #check />
    </div>

    <h2 id="your-jobs" tabindex="-1">Your jobs</h2>
    <p class="hint">
      Your files are never stored, only what pricing needs from them. A job and its results are
      deleted when it expires, so download what you want to keep.
    </p>
    @if (listFailed()) {
      <app-read-failed text="Your jobs could not be read." heading="your-jobs" (again)="read()" />
    } @else if (jobs(); as list) {
      @if (list.length === 0) {
        <p class="hint">No jobs yet.</p>
      } @else {
        <div class="scroll" tabindex="0" role="region" aria-label="Your jobs">
          <table>
            <thead>
              <tr>
                <th scope="col">Added</th>
                <th scope="col">What it is</th>
                <th scope="col">State</th>
                <th scope="col" class="amount">Claims</th>
                <th scope="col" class="amount">Lines</th>
                <th scope="col">Expires</th>
              </tr>
            </thead>
            <tbody>
              @for (job of list; track job.id) {
                <tr>
                  <th scope="row">
                    <a [routerLink]="['/jobs', job.id]">{{ when(job.createdAt) }}</a>
                  </th>
                  <td>{{ jobName(job) }}</td>
                  <td>
                    <app-status [kind]="stateKind(job.state)">{{
                      stateName(job.state)
                    }}</app-status>
                  </td>
                  <td class="amount">{{ job.progress.claimsRead }}</td>
                  <td class="amount">{{ job.progress.linesRead }}</td>
                  <td>{{ when(job.expiresAt) }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    } @else {
      <p role="status">Reading your jobs…</p>
    }
  `,
})
export class JobsPage {
  private readonly api = inject(JobsApi);
  private readonly router = inject(Router);

  protected readonly jobs = signal<readonly Schemas['JobBody'][] | null>(null);
  protected readonly listFailed = signal(false);
  protected readonly provisional = signal(false);
  protected readonly sending = signal(false);
  protected readonly over = signal(false);
  protected readonly failure = signal<string | null>(null);
  /** Whether the last upload can be sent again as it was: it stopped before the server answered. */
  protected readonly retry = signal(false);
  private readonly check = viewChild.required(PaymentCheck);
  protected readonly when = when;
  protected readonly stateName = stateName;
  protected readonly jobName = jobName;
  protected readonly stateKind = stateKind;

  // The file and key of the upload under way; a retry sends the same file with the same key (API-03).
  private pending: {
    file: File;
    key: string;
    provisional: boolean;
  } | null = null;

  constructor() {
    void this.read();
  }

  async read(): Promise<void> {
    this.listFailed.set(false);
    try {
      this.jobs.set((await firstValueFrom(this.api.list())).jobs);
    } catch {
      this.listFailed.set(true);
    }
  }

  protected toggleProvisional(event: Event): void {
    this.provisional.set((event.target as HTMLInputElement).checked);
  }

  protected dragOver(event: DragEvent): void {
    event.preventDefault();
    this.over.set(true);
  }

  protected dropped(event: DragEvent): void {
    event.preventDefault();
    this.over.set(false);
    void this.start([...(event.dataTransfer?.files ?? [])]);
  }

  protected picked(event: Event): void {
    const input = event.target as HTMLInputElement;
    const files = [...(input.files ?? [])];
    input.value = '';
    void this.start(files);
  }

  /** One file becomes a job; with an 835 among them, the files are a payment to check, which has its own place (RCN-01). */
  private async start(files: readonly File[]): Promise<void> {
    if (files.length === 0) {
      return;
    }
    this.failure.set(null);
    this.retry.set(false);
    const kinds = await Promise.all(files.map(fileKind));
    if (kinds.includes('835')) {
      await this.check().take(files);
      return;
    }
    if (files.length > 1) {
      this.failure.set(
        'Add one file at a time here. To check a payment that covers several claim files, use Check what Medicare paid.',
      );
      return;
    }
    // The server's limit and message (RequestLimits), before any of the file is sent.
    const large = sizeProblem(files[0], jobMostBytes, tooLarge);
    if (large) {
      this.failure.set(large);
      return;
    }
    this.pending = {
      file: files[0],
      key: crypto.randomUUID(),
      provisional: this.provisional(),
    };
    await this.send();
  }

  /** The button goes as the sending starts, so its section's heading takes the keyboard. */
  protected sendAgain(): void {
    void this.send();
    focusLater('add-file');
  }

  async send(): Promise<void> {
    const pending = this.pending;
    if (!pending) {
      return;
    }
    this.sending.set(true);
    this.failure.set(null);
    this.retry.set(false);
    try {
      const job = await firstValueFrom(
        this.api.upload([pending.file], pending.provisional, pending.key),
      );
      this.pending = null;
      await this.router.navigate(['/jobs', job.id]);
    } catch (error) {
      const problem =
        error instanceof HttpErrorResponse
          ? (error.error as { detail?: unknown; job?: unknown } | null)
          : null;
      if (typeof problem?.job === 'string') {
        // The file was refused: its job says why.
        this.pending = null;
        await this.router.navigate(['/jobs', problem.job]);
        return;
      }
      const answered = error instanceof HttpErrorResponse && error.status > 0;
      this.retry.set(!answered || (error instanceof HttpErrorResponse && error.status >= 500));
      this.failure.set(
        typeof problem?.detail === 'string'
          ? problem.detail
          : answered
            ? 'The file could not be added.'
            : 'The upload stopped before it finished. Try again to send the same file.',
      );
    } finally {
      this.sending.set(false);
    }
  }
}
