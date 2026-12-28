import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DOCUMENT,
  DestroyRef,
  type ElementRef,
  type OnInit,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { bringIntoView, startsInView } from '../shared/bring-into-view';
import { FieldChecks, cutoffProblem, jobMostBytes, sizeProblem } from '../shared/field-checks';
import { focusLater } from '../shared/focus-later';
import { TheMath } from '../results/math';
import { Status } from '../shared/status';
import { when } from '../shared/when';
import {
  carriesFiles,
  droppedFiles,
  leftBox,
  offered,
  paymentNames,
  performanceYears,
  qualifyingChoices,
} from './claim-files';
import { JobsApi, reconciliationPage, type ReconciliationDownload } from './jobs-api';
import {
  adjustmentText,
  allowedText,
  codesShown,
  codesToCheck,
  comparisonName,
  filesText,
  linesText,
  moneyText,
  notCompared,
  outcomes,
  paymentCells,
  positionText,
  reconciliationStateName,
  reconciliationStatusKind,
  reconciliationStatusName,
  rowCode,
  rowComparisons,
  rowPlace,
  rowReasons,
  shares,
} from './reconciliation-view';

/**
 * Payment reconciliation on a job's page (RCN-01 to RCN-05): Attach 835, then a report once the job is complete:
 * what it comes to, in boxes and codes to check that filter the table (DSN-08), rows comparing each remittance line with its estimate, the
 * most money to check first, the downloads, the transactions' payments and provider-level adjustments apart, a
 * publication cutoff (ING-19), and Delete reconciliation. It supports a person's review; it never says a payment was wrong.
 */
@Component({
  selector: 'app-reconciliation',
  imports: [NgTemplateOutlet, Status, TheMath],
  styleUrls: ['./jobs.scss', './drop.scss', './reconciliation.scss'],
  templateUrl: './reconciliation.html',
})
export class Reconciliation implements OnInit {
  /** The job's ID. */
  readonly id = input.required<string>();
  /** When the job is deleted, as read on the screen: a payment often arrives later. */
  readonly expires = input.required<string>();
  /** Whether the clinicians are qualifying APM participants (ADJ-10), as said for the whole job; null while it is not known. */
  readonly qpStatus = input<string | null>(null);
  /** Whether any line's amounts depend on that; null until the job is priced, and for one priced before Breaking B kept it. */
  readonly depends = input<boolean | null>(null);
  /** The job has its prices: an answer prices it again. */
  readonly priced = input(true);
  /** The job waits for the person to price it: an answer is kept for that, and prices nothing. */
  readonly waits = input(false);
  /** The job changed and is to be read again. */
  readonly answered = output();

  private readonly linesHeading = viewChild<ElementRef<HTMLElement>>('linesHeading');
  private readonly linesBox = viewChild<ElementRef<HTMLElement>>('linesBox');

  private readonly api = inject(JobsApi);
  private readonly document = inject(DOCUMENT);

  protected readonly names = offered(paymentNames);
  protected readonly summary = signal<Schemas['ReconciliationSummary'] | null>(null);
  protected readonly rows = signal<readonly Schemas['ReconciliationResult'][]>([]);
  /** How far reading the rows got: an empty table says that, and "no rows" only once they were read. */
  protected readonly reading = signal<'reading' | 'read' | 'failed'>('reading');
  /** The result, or the code, the table shows only the lines of; never both, so one press shows what it says. */
  protected readonly status = signal<string | null>(null);
  protected readonly only = signal<string | null>(null);
  protected readonly sending = signal(false);
  protected readonly qualifying = qualifyingChoices;
  protected readonly years = performanceYears();
  /** The answer chosen and not yet sent; null for none. */
  private readonly pickedAnswer = signal<string | null>(null);
  protected readonly chosen = computed(() => this.pickedAnswer() ?? this.qpStatus() ?? '');
  /** The question was used here, so it stays, whatever was answered and whether or not there is a payment. */
  protected readonly asked = signal(false);
  /**
   * Asked with a payment to compare, and only where the answer changes an amount (ADJ-10): a job of equipment has no use for
   * it. Until that is known, an answer given stays in view.
   */
  protected readonly asks = computed(() => {
    const [answered, depends] = [this.qpStatus() !== null, this.depends()];
    const useful = answered || this.summary() !== null;
    return (
      this.asked() || (depends === null ? answered || (this.priced() && useful) : depends && useful)
    );
  });
  protected readonly answering = signal(false);
  protected readonly repricing = signal(false);
  /** An answer was saved for the pricing still to come. */
  protected readonly kept = signal(false);
  protected readonly act = computed(() =>
    this.waits() ? 'Save this answer' : 'Price again with this answer',
  );
  protected readonly over = signal(false);
  protected readonly notice = signal<string | null>(null);
  protected readonly traces = signal(false);
  protected readonly cutoff = signal('');
  protected readonly checks = new FieldChecks(() => cutoffProblem(this.cutoff()));
  /** The cursor of each page shown so far; the last is the current page's. */
  private readonly cursors = signal<readonly number[]>([0]);
  protected readonly next = signal<number | null>(null);
  /** The estimates whose math is open, by their place on the page. */
  protected readonly mathOpen = signal<ReadonlySet<string>>(new Set());
  protected readonly pageNumber = computed(() => this.cursors().length);
  /** Which of the lines the page shows, "1 to 10 of 214": every row of the result or code chosen, claims not read included. */
  protected readonly position = computed(() => {
    const code = this.codes().find((c) => c.code === this.only());
    const all =
      code?.lines ??
      (this.summary()?.counts ?? [])
        .filter((c) => this.status() === null || c.status === this.status())
        .reduce((sum, c) => sum + Number(c.lines), 0);
    const first = (this.pageNumber() - 1) * reconciliationPage + 1;
    return positionText(first, this.rows().length, all);
  });
  /** The folded part's name says what is in it, so an adjustment that took money back is not missed. */
  protected readonly filesText = computed(() =>
    filesText(this.summary()?.files.length ?? 0, this.providerAdjustments().length),
  );
  /** What the report comes to (RCN-05): a box for each result, the bar over them, and why the rest was not compared. */
  protected readonly outcomes = computed(() => {
    const totals = this.summary()?.totals;
    return totals ? outcomes(totals) : [];
  });
  protected readonly shares = computed(() => {
    const totals = this.summary()?.totals;
    return totals ? shares(totals) : [];
  });
  /** The codes with something to check (RCN-05), the first few until all are asked for. */
  protected readonly codes = computed(() =>
    codesToCheck(this.summary()?.codes ?? [], this.summary()?.counts ?? []),
  );
  protected readonly allCodes = signal(false);
  protected readonly codesListed = computed(() =>
    this.allCodes() ? this.codes() : this.codes().slice(0, codesShown),
  );
  protected readonly left = computed(() => notCompared(this.summary()?.counts ?? []));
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
  protected readonly place = rowPlace;
  protected readonly code = rowCode;
  protected readonly comparisons = rowComparisons;
  protected readonly reasons = rowReasons;
  protected readonly payment = paymentCells;
  protected readonly allowed = allowedText;
  protected readonly lines = (count: number | string): string => linesText(Number(count));
  protected readonly comparisonName = comparisonName;
  protected readonly money = moneyText;
  protected readonly adjustment = adjustmentText;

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
    if (summary.state === 'complete' || summary.state === 'failed') {
      this.repricing.set(false);
    }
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
      page = await firstValueFrom(
        this.api.reconciliationLines(this.id(), after, {
          status: this.status(),
          code: this.only(),
        }),
      );
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 409) {
        await this.read();
      } else {
        // The rows on the screen may belong to another result or code, so they go.
        this.rows.set([]);
        this.next.set(null);
        this.reading.set('failed');
      }
      return;
    }
    this.notice.set(null);
    this.rows.set(page.lines);
    this.mathOpen.set(new Set());
    this.reading.set('read');
    this.next.set(page.next === null ? null : Number(page.next));
  }

  /** Selecting a result filters the table to its status; selecting it again shows every row (DSN-08). */
  protected async chooseStatus(status: string): Promise<void> {
    this.status.set(this.status() === status ? null : status);
    this.only.set(null);
    this.cursors.set([0]);
    await this.readPage(0);
    this.toLines();
  }

  /** Selecting a code shows its lines, whatever their result; selecting it again shows every line. */
  protected async chooseCode(code: string): Promise<void> {
    this.only.set(this.only() === code ? null : code);
    this.status.set(null);
    this.cursors.set([0]);
    await this.readPage(0);
    this.toLines();
  }

  /** Its button goes away with what it undid, so the keyboard goes on from the lines. */
  protected async showEvery(): Promise<void> {
    this.showAll();
    this.linesHeading()?.nativeElement.focus({ preventScroll: true });
    await this.readPage(0);
  }

  /** What a result or a code selects shows in the lines: brought into view where they are out of sight. */
  private toLines(): void {
    if (!startsInView(this.linesHeading()?.nativeElement, this.linesBox()?.nativeElement)) {
      this.toFirstLine();
    }
  }

  /** Every line again, from the first: a report made again may have other results and codes. */
  private showAll(): void {
    this.status.set(null);
    this.only.set(null);
    this.cursors.set([0]);
  }

  protected async nextPage(): Promise<void> {
    const next = this.next();
    if (next !== null) {
      this.cursors.set([...this.cursors(), next]);
      await this.readPage(next);
      this.toFirstLine();
    }
  }

  protected async previousPage(): Promise<void> {
    const cursors = this.cursors().slice(0, -1);
    if (cursors.length > 0) {
      this.cursors.set(cursors);
      await this.readPage(cursors[cursors.length - 1] ?? 0);
      this.toFirstLine();
    }
  }

  /** Shows or hides how a line's estimate was worked out, under it (EXP-01). */
  protected toggleMath(key: string): void {
    const open = new Set(this.mathOpen());
    if (!open.delete(key)) {
      open.add(key);
    }
    this.mathOpen.set(open);
  }

  /** Another page starts at its first line, for the eye and for the keyboard. */
  private toFirstLine(): void {
    bringIntoView(this.linesHeading()?.nativeElement, 'start');
  }

  protected choose(answer: string): void {
    this.asked.set(true);
    this.kept.set(false);
    this.pickedAnswer.set(answer);
  }

  /**
   * Prices the job and compares its payments again with the answer (ADJ-10), or keeps it for a job not priced yet; one that
   * is refused stays chosen.
   */
  protected async answer(field: HTMLSelectElement): Promise<void> {
    if (this.answering()) {
      return;
    }
    const answer = this.chosen();
    this.notice.set(null);
    this.answering.set(true);
    try {
      await firstValueFrom(
        this.api.review(this.id(), {
          claims: null,
          priceAll: null,
          qpStatus: answer === '' ? 'unknown' : answer,
        }),
      );
      // The button goes with the answer sent, so the keyboard goes back to the choice.
      field.focus();
      this.repricing.set(!this.waits());
      this.kept.set(this.waits());
      this.showAll();
      this.answered.emit();
      await this.read();
    } catch (error) {
      this.notice.set(
        error instanceof HttpErrorResponse && error.status === 409
          ? 'The job is being priced, so your answer was not saved. Choose “Price again with this answer” once it is complete.'
          : `Your answer was not saved. Choose “${this.act()}” to try again.`,
      );
    } finally {
      this.answering.set(false);
    }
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
    void this.attachAll(files, folders);
  }

  protected picked(event: Event): void {
    const field = event.target as HTMLInputElement;
    const files = [...(field.files ?? [])];
    field.value = '';
    void this.attachAll(files);
  }

  /** One after another, so each is read and refused on its own; what one cannot be used for is said by its name. */
  private async attachAll(files: readonly File[], folders: string | null = null): Promise<void> {
    if (this.sending() || (files.length === 0 && folders === null)) {
      return;
    }
    const problems = folders === null ? [] : [folders];
    this.notice.set(null);
    for (const file of files) {
      const problem = await this.attach(file);
      if (problem !== null) {
        problems.push(files.length > 1 ? `${file.name}: ${problem}` : problem);
      }
    }
    this.notice.set(problems.length === 0 ? null : problems.join(' '));
  }

  /** Attach 835 (RCN-01): the file is read once as it streams, and only the fields reconciliation uses are kept. */
  private async attach(file: Blob): Promise<string | null> {
    const large = sizeProblem(file, jobMostBytes, 'Attach a file of at most 100 MB.');
    if (large !== null) {
      return large;
    }
    this.sending.set(true);
    try {
      const before = this.summary()?.files.length ?? 0;
      const after = await firstValueFrom(this.api.attach(this.id(), file));
      this.showAll();
      await this.read();
      return before > 0 && after.files.length === before
        ? 'This file is attached already, so it was not added again.'
        : null;
    } catch (error) {
      return problemText(error, 'The 835 file could not be attached.');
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
      this.showAll();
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
      this.showAll();
      this.reading.set('reading');
      focusLater('attach-835');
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
