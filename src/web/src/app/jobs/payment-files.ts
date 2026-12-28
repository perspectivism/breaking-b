import { HttpErrorResponse } from '@angular/common/http';
import { DOCUMENT, Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { bringIntoView } from '../shared/bring-into-view';
import { jobMostBytes, mostPayments } from '../shared/field-checks';
import { type FileKind, distinctNames, fileKind, namedProblem, sameBytes } from './claim-files';
import { JobsApi } from './jobs-api';

/** A file chosen, with what it is. */
export interface Chosen {
  readonly file: File;
  readonly kind: FileKind;
}

/**
 * The claims and payments to compare (RCN-01), and what is being sent of them. They are kept apart from the page, so
 * that whoever leaves and comes back while they are sent still sees them, and why one was refused. A page left at any
 * other time drops them.
 */
@Injectable({ providedIn: 'root' })
export class PaymentFiles {
  private readonly api = inject(JobsApi);

  readonly chosen = signal<readonly Chosen[]>([]);
  /** Whether the clinicians are qualifying APM participants (ADJ-10): qp, notQp, or empty while it is not known. */
  readonly qpStatus = signal('');
  readonly sending = signal<string | null>(null);
  readonly problem = signal<string | null>(null);

  // The claim files' key: the same files sent again are the same job (API-03), so a payment that was refused can be
  // replaced without adding the claims twice.
  private key = crypto.randomUUID();
  private job: string | null = null;
  private open: ((job: string) => Promise<unknown>) | null = null;
  private person: string | null = null;
  // Which sending is under way: one given up, as when another person signed in, changes nothing here.
  private run = 0;

  constructor() {
    // The tab is closed or reloaded: whatever is still being sent stops with it, so a job left would be half a check. A
    // page the browser brings back starts a job of its own.
    inject(DOCUMENT).defaultView?.addEventListener('pagehide', () => {
      this.key = crypto.randomUUID();
      this.discard(true);
    });
  }

  /** The page is shown, to this person, and opens the job once the payments are in. */
  shown(person: string | null, open: (job: string) => Promise<unknown>): void {
    if (this.person !== person) {
      this.clear();
    }
    this.person = person;
    this.open = open;
  }

  /**
   * The page was left. While files are still being sent it goes on: the payment check is then in the list of jobs.
   * Without a comparison, the job made from the claims is of no use to anyone.
   */
  left(): void {
    this.open = null;
    if (this.sending() === null) {
      this.discard();
      this.clear();
    }
  }

  /** A file's name, with a number where another file has the same one. */
  name(chosen: Chosen): string {
    const all = this.chosen();
    return distinctNames(all.map((c) => c.file.name))[all.indexOf(chosen)] ?? chosen.file.name;
  }

  files(payments: boolean): readonly Chosen[] {
    return this.chosen().filter((c) => (c.kind === '835') === payments);
  }

  /** Each file goes to the part its content says, wherever it was dropped or chosen. */
  async add(files: readonly File[], folders: string | null = null): Promise<void> {
    if (files.length === 0 && folders === null) {
      return;
    }
    // Files can still be dropped where the buttons are off.
    if (this.sending() !== null) {
      this.problem.set(
        'Your files are still being added, so this one was not. Add it once their job opens.',
      );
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

  remove(gone: Chosen): void {
    this.problem.set(null);
    this.change(this.chosen().filter((c) => c !== gone));
  }

  /** The claims are priced by the answer, so another one is another job. */
  choose(status: string): void {
    this.qpStatus.set(status);
    this.key = crypto.randomUUID();
    this.discard();
  }

  async compare(): Promise<void> {
    if (this.sending() !== null) {
      return;
    }
    const missing = this.missing();
    this.problem.set(missing);
    if (missing !== null) {
      this.toProblem();
      return;
    }
    const run = ++this.run;
    const claims = this.files(false).map((c) => c.file);
    const names = this.files(false).map((c) => this.name(c));
    let job: Schemas['JobBody'];
    this.sending.set('Reading the claims…');
    try {
      job = await firstValueFrom(this.api.upload(claims, false, this.key, this.qpStatus()));
      if (run !== this.run) {
        return;
      }
      this.job = job.id;
    } catch (error) {
      if (run !== this.run) {
        return;
      }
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
        if (run !== this.run) {
          return;
        }
        const said = detail(error);
        this.fail(
          said === null
            ? `${this.name(payment)} could not be added. Check your connection, then choose Compare payments again.`
            : `${this.name(payment)}: ${said}`,
        );
        return;
      }
      if (run !== this.run) {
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
    if (run === this.run) {
      this.job = null;
      await this.open?.(job.id);
      this.clear();
    }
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

  private fail(text: string): void {
    this.sending.set(null);
    this.problem.set(text);
    if (this.open) {
      this.toProblem();
    } else {
      // Nobody may come back to it, so the job of the claims is not left half done; the files wait here.
      this.key = crypto.randomUUID();
      this.discard();
    }
  }

  private toProblem(): void {
    setTimeout(() => {
      bringIntoView(document.getElementById('check-problem'), 'nearest');
    });
  }

  private discard(closing = false): void {
    if (this.job !== null) {
      this.api.delete(this.job, closing).subscribe({ error: () => undefined });
      this.job = null;
    }
  }

  private clear(): void {
    this.run++;
    this.key = crypto.randomUUID();
    this.job = null;
    this.chosen.set([]);
    this.qpStatus.set('');
    this.sending.set(null);
    this.problem.set(null);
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
