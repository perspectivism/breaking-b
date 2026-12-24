import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { jobMostBytes, sizeProblem } from '../shared/field-checks';
import { focusLater } from '../shared/focus-later';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { when } from '../shared/when';
import { JobsApi } from './jobs-api';
import { formatName, stateKind, stateName } from './job-view';

const tooLarge = 'Upload at most 100 MB; split a larger file into several jobs.';

/**
 * Bulk jobs (BULK-01): a CSV batch, an 837P file or an 837I outpatient file is added with Choose file or by drag and
 * drop, never pasted, and read once as it streams; each person sees only their own jobs (BULK-06).
 */
@Component({
  selector: 'app-jobs-page',
  imports: [ReadFailed, RouterLink, Status],
  styleUrl: './jobs.scss',
  template: `
    <h1>Bulk jobs</h1>
    <p class="intro">
      Price many claims at once from a file, and compare what Medicare paid with what it should have
      allowed.
    </p>
    <p class="hint">
      Price a CSV batch, an 837P professional claim file or an 837I outpatient claim file. Drop an
      837 file with its 835 remittance file to compare payments too. Files are read once and not
      kept; only the pricing inputs are, until you delete the job or it expires.
    </p>

    <section
      class="drop"
      [class.over]="over()"
      aria-labelledby="add-file"
      (dragover)="dragOver($event)"
      (dragleave)="over.set(false)"
      (drop)="dropped($event)"
    >
      <h2 id="add-file" tabindex="-1">Add a file</h2>
      <p class="hint">
        Drop a file here, or choose one; or an 837 file and its 835 file together. At most 100 MB
        and 50,000 claims a file.
      </p>
      <label class="check">
        <input type="checkbox" [checked]="provisional()" (change)="toggleProvisional($event)" />
        If rates for a date are not loaded, estimate with the latest loaded and label it
      </label>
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
          Choose file
        </button>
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
          @if (jobAdded(); as added) {
            <a [routerLink]="['/jobs', added]">Open the job</a>
          }
        </p>
      }
    </section>

    <h2 id="your-jobs" tabindex="-1">Your jobs</h2>
    @if (listFailed()) {
      <app-read-failed text="Your jobs could not be read." heading="your-jobs" (again)="read()" />
    } @else if (jobs(); as list) {
      @if (list.length === 0) {
        <p class="hint">No jobs yet. Jobs are deleted when they expire.</p>
      } @else {
        <div class="scroll" tabindex="0" role="region" aria-label="Your jobs">
          <table>
            <thead>
              <tr>
                <th scope="col">Added</th>
                <th scope="col">File type</th>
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
                  <td>{{ formatName(job.format) }}</td>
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
  /** A job added whose 835 could not be attached, to open from the message. */
  protected readonly jobAdded = signal<string | null>(null);
  protected readonly when = when;
  protected readonly stateName = stateName;
  protected readonly formatName = formatName;
  protected readonly stateKind = stateKind;

  // The file and key of the upload under way, and an 835 to attach to its job; a retry sends the same file with the
  // same key (API-03).
  private pending: {
    file: File;
    key: string;
    provisional: boolean;
    remittance: File | null;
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

  /**
   * One file becomes a job; an 837 file with an 835 file becomes a job with the 835 attached (RCN-01). Which is the
   * 835 is read from its header, as the server reads it.
   */
  private async start(files: readonly File[]): Promise<void> {
    if (files.length === 0) {
      return;
    }
    this.failure.set(null);
    this.retry.set(false);
    this.jobAdded.set(null);
    const remittances = await Promise.all(files.map(isRemittance));
    const claims = files.filter((_, i) => !remittances[i]);
    const answers = files.filter((_, i) => remittances[i]);
    if (files.length > 2 || claims.length !== 1 || answers.length > 1) {
      this.failure.set(
        claims.length === 0
          ? 'This is an 835 remittance file. Attach it on the page of the 837 job it answers, or add it together with its 837 file.'
          : 'Add one file, or one 837 file with its 835 file.',
      );
      return;
    }
    // The server's limit and message (RequestLimits), before any of the file is sent.
    const large = files
      .map((f) => sizeProblem(f, jobMostBytes, tooLarge))
      .find((problem) => problem !== null);
    if (large) {
      this.failure.set(large);
      return;
    }
    this.pending = {
      file: claims[0],
      key: crypto.randomUUID(),
      provisional: this.provisional(),
      remittance: answers[0] ?? null,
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
        this.api.upload(pending.file, pending.provisional, pending.key),
      );
      this.pending = null;
      if (pending.remittance && job.state !== 'rejected') {
        try {
          await firstValueFrom(this.api.attach(job.id, pending.remittance));
        } catch (error) {
          const detail =
            error instanceof HttpErrorResponse
              ? (error.error as { detail?: unknown } | null)?.detail
              : null;
          this.failure.set(
            `The 837 file was added, but the 835 file could not be attached${typeof detail === 'string' ? `: ${detail}` : '.'} Attach it on the job's page.`,
          );
          this.jobAdded.set(job.id);
          return;
        }
      }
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

/** Whether a file is an 835 remittance: its functional group header names the 835 implementation (S18, GS08). */
async function isRemittance(file: File): Promise<boolean> {
  const start = await file.slice(0, 4096).text();
  return start.includes('005010X221');
}
