import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DOCUMENT,
  DestroyRef,
  type OnInit,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { FieldChecks, cutoffProblem, jobMostBytes, sizeProblem } from '../shared/field-checks';
import { Status } from '../shared/status';
import { when } from '../shared/when';
import { JobsApi, type ReconciliationDownload } from './jobs-api';
import {
  adjustmentsText,
  comparisonName,
  moneyText,
  reconciliationStateName,
  reconciliationStatusKind,
  reconciliationStatusName,
  rowCode,
  jobPlace,
  remittancePlace,
  statusBars,
} from './reconciliation-view';

/**
 * Payment reconciliation on a job's page (RCN-01 to RCN-05): Attach 835, then a report once the job is complete:
 * the status chart that filters the table (DSN-08), rows comparing each remittance line with its estimate, the
 * transactions' payments and provider-level adjustments apart, a publication cutoff (ING-19), the downloads, and
 * Delete reconciliation. It supports a person's review; it never says a payment was wrong.
 */
@Component({
  selector: 'app-reconciliation',
  imports: [Status],
  styleUrl: './jobs.scss',
  templateUrl: './reconciliation.html',
})
export class Reconciliation implements OnInit {
  /** The job's ID. */
  readonly id = input.required<string>();

  private readonly api = inject(JobsApi);
  private readonly document = inject(DOCUMENT);

  protected readonly summary = signal<Schemas['ReconciliationSummary'] | null>(null);
  protected readonly rows = signal<readonly Schemas['ReconciliationResult'][]>([]);
  /** How far reading the rows got: an empty table says that, and "no rows" only once they were read. */
  protected readonly reading = signal<'reading' | 'read' | 'failed'>('reading');
  protected readonly status = signal<string | null>(null);
  protected readonly sending = signal(false);
  protected readonly over = signal(false);
  protected readonly notice = signal<string | null>(null);
  protected readonly traces = signal(false);
  protected readonly cutoff = signal('');
  protected readonly checks = new FieldChecks(() => cutoffProblem(this.cutoff()));
  /** The cursor of each page shown so far; the last is the current page's. */
  private readonly cursors = signal<readonly number[]>([0]);
  protected readonly next = signal<number | null>(null);
  protected readonly pageNumber = computed(() => this.cursors().length);
  protected readonly bars = computed(() => statusBars(this.summary()?.counts ?? []));
  protected readonly providerAdjustments = computed(() =>
    (this.summary()?.files ?? []).flatMap((f) =>
      f.payments.flatMap((p) =>
        p.providerAdjustments.map((a) => ({ file: f.file, transaction: p.transaction, ...a })),
      ),
    ),
  );

  protected readonly when = when;
  protected readonly stateName = reconciliationStateName;
  protected readonly statusName = reconciliationStatusName;
  protected readonly statusKind = reconciliationStatusKind;
  protected readonly jobPlace = jobPlace;
  protected readonly remittancePlace = remittancePlace;
  protected readonly code = rowCode;
  protected readonly comparisonName = comparisonName;
  protected readonly money = moneyText;
  protected readonly adjustments = adjustmentsText;

  private timer: ReturnType<typeof setTimeout> | null = null;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.stopPolling();
    });
  }

  ngOnInit(): void {
    void this.read();
  }

  async read(): Promise<void> {
    this.stopPolling();
    let summary: Schemas['ReconciliationSummary'];
    try {
      summary = await firstValueFrom(this.api.reconciliation(this.id()));
    } catch (error) {
      if (!(error instanceof HttpErrorResponse && error.status === 404)) {
        this.notice.set('The payment reconciliation could not be read.');
      }
      this.summary.set(null);
      return;
    }
    this.summary.set(summary);
    this.cutoff.set(summary.publishedAsOf ?? '');
    if (summary.state === 'complete') {
      this.cursors.set([0]);
      await this.readPage(0);
    } else if (summary.state !== 'failed') {
      // It waits for the job to be priced, then compares: checked every 5 seconds.
      this.timer = setTimeout(() => void this.read(), 5000);
    }
  }

  private stopPolling(): void {
    if (this.timer) {
      clearTimeout(this.timer);
      this.timer = null;
    }
  }

  /** A page of rows; when the report is being made again (409), the summary is read again and polled. */
  private async readPage(after: number): Promise<void> {
    let page: Schemas['ReconciliationLinesBody'];
    try {
      page = await firstValueFrom(this.api.reconciliationLines(this.id(), after, this.status()));
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 409) {
        await this.read();
      } else {
        // The rows on the screen may belong to another status, so they go.
        this.rows.set([]);
        this.next.set(null);
        this.reading.set('failed');
      }
      return;
    }
    this.notice.set(null);
    this.rows.set(page.lines);
    this.reading.set('read');
    this.next.set(page.next === null ? null : Number(page.next));
  }

  /** Selecting a bar filters the table to its status; selecting it again shows every row (DSN-08). */
  protected async chooseBar(status: string): Promise<void> {
    this.status.set(this.status() === status ? null : status);
    this.cursors.set([0]);
    await this.readPage(0);
  }

  protected async nextPage(): Promise<void> {
    const next = this.next();
    if (next !== null) {
      this.cursors.set([...this.cursors(), next]);
      await this.readPage(next);
    }
  }

  protected async previousPage(): Promise<void> {
    const cursors = this.cursors().slice(0, -1);
    if (cursors.length > 0) {
      this.cursors.set(cursors);
      await this.readPage(cursors[cursors.length - 1] ?? 0);
    }
  }

  protected dragOver(event: DragEvent): void {
    event.preventDefault();
    this.over.set(true);
  }

  protected dropped(event: DragEvent): void {
    event.preventDefault();
    this.over.set(false);
    const file = event.dataTransfer?.files[0];
    if (file) {
      void this.attach(file);
    }
  }

  protected picked(event: Event): void {
    const field = event.target as HTMLInputElement;
    const file = field.files?.[0];
    field.value = '';
    if (file) {
      void this.attach(file);
    }
  }

  /** Attach 835 (RCN-01): the file is read once as it streams, and only the fields reconciliation uses are kept. */
  async attach(file: Blob): Promise<void> {
    this.notice.set(sizeProblem(file, jobMostBytes, 'Attach a file of at most 100 MB.'));
    if (this.notice() !== null) {
      return;
    }
    this.sending.set(true);
    try {
      await firstValueFrom(this.api.attach(this.id(), file));
      this.status.set(null);
      await this.read();
    } catch (error) {
      this.notice.set(problemText(error, 'The 835 file could not be attached.'));
    } finally {
      this.sending.set(false);
    }
  }

  protected typeCutoff(event: Event): void {
    this.cutoff.set((event.target as HTMLInputElement).value);
    this.checks.typed('cutoff');
  }

  /** Compares again with the releases published by the day, or, with none, the job's own data (ING-19). */
  protected async compare(publishedAsOf: string | null): Promise<void> {
    if (publishedAsOf !== null && !this.checks.all(['cutoff'])) {
      return;
    }
    this.notice.set(null);
    try {
      await firstValueFrom(this.api.compareAsOf(this.id(), publishedAsOf));
      this.status.set(null);
      await this.read();
    } catch (error) {
      this.notice.set(problemText(error, 'The comparison could not be started.'));
    }
  }

  protected async download(file: ReconciliationDownload): Promise<void> {
    this.notice.set(null);
    try {
      const response = await firstValueFrom(
        this.api.download(this.id(), file, this.traces() && file.endsWith('json')),
      );
      const url = URL.createObjectURL(response.body ?? new Blob());
      const link = this.document.createElement('a');
      link.href = url;
      link.download = `job-${this.id()}-${file}`;
      link.click();
      setTimeout(() => {
        URL.revokeObjectURL(url);
      });
    } catch {
      this.notice.set('The download failed. Try again.');
    }
  }

  protected toggleTraces(event: Event): void {
    this.traces.set((event.target as HTMLInputElement).checked);
  }

  /** Delete reconciliation: the 835 files and the report go at once; the job stays. */
  protected async remove(): Promise<void> {
    if (
      !this.document.defaultView?.confirm(
        'Delete the attached 835 files and the reconciliation report? The job stays.',
      )
    ) {
      return;
    }
    try {
      await firstValueFrom(this.api.deleteReconciliation(this.id()));
      this.stopPolling();
      this.summary.set(null);
      this.rows.set([]);
      this.reading.set('reading');
    } catch {
      this.notice.set('The reconciliation could not be deleted. Try again.');
    }
  }
}

/** The server's reason, when it gave one. */
function problemText(error: unknown, otherwise: string): string {
  const problem =
    error instanceof HttpErrorResponse ? (error.error as { detail?: unknown } | null) : null;
  return typeof problem?.detail === 'string' ? problem.detail : otherwise;
}
