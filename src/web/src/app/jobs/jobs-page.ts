import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal, viewChild } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { Patience } from '../api/patience';
import { CsvExample } from '../shared/csv-example';
import { jobMostBytes, sizeProblem } from '../shared/field-checks';
import { focusLater } from '../shared/focus-later';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { when } from '../shared/when';
import {
  type FileKind,
  batchNames,
  carriesFiles,
  droppedFiles,
  leftBox,
  fileKind,
  offered,
} from './claim-files';
import { JobsApi } from './jobs-api';
import { jobName, stateKind, stateName } from './job-view';
import { PaymentCheck } from './payment-check';
import { today } from '../worksheet/model';

const tooLarge = 'Upload at most 100 MB; split a larger file into several jobs.';

/**
 * Bulk jobs (BULK-01): a CSV batch, an 837P file or an 837I outpatient file is added with Choose file or by drag and
 * drop, never pasted, and read once as it streams; a payment is checked against the claims it answers (RCN-01). Each
 * person sees only their own jobs (BULK-06).
 */
@Component({
  selector: 'app-jobs-page',
  imports: [CsvExample, PaymentCheck, ReadFailed, RouterLink, Status],
  styleUrls: ['./jobs.scss', './drop.scss'],
  template: `
    <h1>Bulk jobs</h1>
    <p class="intro">
      Price a whole file of claims at once, or check a Medicare payment against the claims it paid.
    </p>

    <div class="choices screen-only">
      <section
        class="drop choice-card"
        [class.over]="over()"
        aria-labelledby="add-file"
        (dragover)="dragOver($event)"
        (dragleave)="dragLeft($event)"
        (drop)="dropped($event)"
      >
        <p class="let-go" aria-hidden="true"><span>Let go to add this file</span></p>
        <h2 id="add-file" tabindex="-1">Estimate what Medicare should pay</h2>
        <p>
          Use this before you bill. Add a claim file to see each line’s allowed amount, what
          Medicare should pay and what the patient owes. If a claim is missing something, you can
          fix it before it is priced.
        </p>
        <p class="hint">
          Accepts one CSV, 837P (professional) or 837I (hospital outpatient) file, up to 100 MB and
          50,000 claims.
        </p>
        <details class="csv-example">
          <summary>See an example CSV file</summary>
          <app-csv-example [bulk]="true" [date]="today" />
        </details>
        <label class="check">
          <input
            type="checkbox"
            aria-describedby="earlier-hint"
            [checked]="provisional()"
            (change)="toggleProvisional($event)"
          />
          Use earlier rates when Medicare hasn’t published new ones yet
        </label>
        <p class="hint under-check" id="earlier-hint">
          Checked: a line whose date has no rates yet is priced with the latest earlier ones, and
          marked so you can tell. Not checked: that line gets no estimate.
        </p>
        <div class="actions">
          <input
            #picker
            hidden
            type="file"
            multiple
            [attr.accept]="names"
            (change)="picked($event)"
          />
          <button type="button" class="primary" [disabled]="sending()" (click)="picker.click()">
            Choose claim file
          </button>
          @if (!sending()) {
            <span class="hint">or drop it here</span>
          }
          @if (sending()) {
            <span role="status">{{
              starting()
                ? 'Breaking B is still starting. It reads your file as soon as it is ready…'
                : 'Reading the file…'
            }}</span>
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
      Breaking B doesn’t keep the files you add, only the details it needs to price them. Each job
      and its results are deleted on the date under Expires, so download anything you want to keep.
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
                <th scope="col">Type</th>
                <th scope="col">Status</th>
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
  protected readonly names = offered(batchNames);
  protected readonly today = today();
  private readonly api = inject(JobsApi);
  private readonly router = inject(Router);

  protected readonly jobs = signal<readonly Schemas['JobBody'][] | null>(null);
  protected readonly listFailed = signal(false);
  protected readonly provisional = signal(false);
  protected readonly sending = signal(false);
  protected readonly starting = inject(Patience).starting;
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

  /** This page was left: a file still being added goes on, and its job opens only from the list. */
  private left = false;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.left = true;
    });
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
    if (folders !== null) {
      this.failure.set(folders);
      this.retry.set(false);
      return;
    }
    void this.start(files);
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
    // A file can still be dropped where the button is off.
    if (this.sending()) {
      this.failure.set(
        'Your first file is still being added, so this one was not. Add it once the first one’s job opens.',
      );
      this.retry.set(false);
      return;
    }
    this.failure.set(null);
    this.retry.set(false);
    let kinds: FileKind[];
    try {
      kinds = await Promise.all(files.map(fileKind));
    } catch {
      this.failure.set(
        'The file could not be read. Check that it is still there, then add it again.',
      );
      return;
    }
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

  /** Opens the file's job, unless this page was left meanwhile: the job is in its list. */
  private async open(job: string): Promise<void> {
    if (!this.left) {
      await this.router.navigate(['/jobs', job]);
    }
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
      await this.open(job.id);
    } catch (error) {
      const problem =
        error instanceof HttpErrorResponse
          ? (error.error as { detail?: unknown; job?: unknown } | null)
          : null;
      if (typeof problem?.job === 'string') {
        // The file was refused: its job says why.
        this.pending = null;
        await this.open(problem.job);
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
