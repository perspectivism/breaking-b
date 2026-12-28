import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { JobsApi } from './jobs-api';

/**
 * The claim file being added (BULK-01). It is kept apart from the page, so that whoever leaves and comes back while
 * it is sent, as while Breaking B starts, still sees it, and why it was refused. A page left once it is over drops it.
 */
@Injectable({ providedIn: 'root' })
export class ClaimUpload {
  private readonly api = inject(JobsApi);

  readonly sending = signal(false);
  readonly failure = signal<string | null>(null);
  /** Whether the last upload can be sent again as it was: it stopped before the server answered. */
  readonly retry = signal(false);

  // The file and key of the upload under way; a retry sends the same file with the same key (API-03).
  private pending: { file: File; key: string; provisional: boolean } | null = null;
  private open: ((job: string) => Promise<unknown>) | null = null;
  private person: string | null = null;

  /** The page is shown, to this person, and opens the job once the file is in. */
  shown(person: string | null, open: (job: string) => Promise<unknown>): void {
    if (this.person !== person) {
      this.clear();
    }
    this.person = person;
    this.open = open;
  }

  /** The page was left: a file still being added goes on, and its job is then in the list. */
  left(): void {
    this.open = null;
    if (!this.sending()) {
      this.clear();
    }
  }

  refuse(why: string | null): void {
    this.failure.set(why);
    this.retry.set(false);
  }

  add(file: File, provisional: boolean): Promise<void> {
    this.pending = { file, key: crypto.randomUUID(), provisional };
    return this.send();
  }

  async send(): Promise<void> {
    const pending = this.pending;
    if (!pending) {
      return;
    }
    this.sending.set(true);
    this.refuse(null);
    try {
      const job = await firstValueFrom(
        this.api.upload([pending.file], pending.provisional, pending.key),
      );
      if (this.pending === pending) {
        await this.done(job.id);
      }
    } catch (error) {
      if (this.pending !== pending) {
        return;
      }
      const problem =
        error instanceof HttpErrorResponse
          ? (error.error as { detail?: unknown; job?: unknown } | null)
          : null;
      if (typeof problem?.job === 'string' && this.open) {
        // The file was refused: its job says why.
        await this.done(problem.job);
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
      this.sending.set(false);
    }
  }

  private async done(job: string): Promise<void> {
    await this.open?.(job);
    this.clear();
  }

  private clear(): void {
    this.pending = null;
    this.sending.set(false);
    this.refuse(null);
  }
}
