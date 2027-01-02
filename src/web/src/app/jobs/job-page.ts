import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DOCUMENT,
  DestroyRef,
  ElementRef,
  type OnInit,
  computed,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { systemName } from '../results/view';
import { RuleNames } from '../results/sources';
import { Leave } from '../admin/leave';
import { inputShapes } from '../core/input-shapes';
import { afterLayout, bringIntoView, startsInView } from '../shared/bring-into-view';
import { FieldChecks } from '../shared/field-checks';
import { ReadFailed } from '../shared/read-failed';
import { rentalMonth, type RentalMonth } from '../shared/rental-month';
import { Status } from '../shared/status';
import { Typed } from '../shared/typed';
import { when } from '../shared/when';
import { holds, matches, money, plain } from '../worksheet/model';
import { WorksheetStore } from '../worksheet/worksheet-store';
import { Reconciliation } from './reconciliation';
import { type Download, JobsApi, type ResultFilter, resultsPage } from './jobs-api';
import { positionText } from './reconciliation-view';
import {
  chargeReviewName,
  type Choice,
  asksCcn as hasCcn,
  ccnOf,
  choices,
  claimWorksheet,
  countOf,
  mixedProviderTypes,
  restrictedLines,
  formatName,
  resultRow,
  stateKind,
  stateName,
  statusKind,
  statusName,
  rowKind,
  rowStatus,
  barsOf,
  flaggedClaims,
  reasonChoice,
  dollars,
  partial,
} from './job-view';

/** A line being edited in review: its fields as typed. */
interface EditLine {
  readonly line: number;
  code: string;
  modifiers: string;
  units: string;
  dateOfService: string;
  zip: string;
  state: string;
  charge: string;
  rentalMonth: string;
  /** The code that is rented by the month, and the rule that says for how many, which gives the choices; null for any other. */
  readonly asksMonth: { readonly code: string; readonly rule: string | null } | null;
  patients: string;
  /** The hospital's CCN, for an 837I line (EDI-02). */
  ccn: string;
}

type CellField = Exclude<keyof EditLine, 'line' | 'dateOfService' | 'asksMonth'>;

/** Why a typed cell breaks the rule the server applies to it (LineShapes), with its message; null when it holds. */
export function cellProblem(field: CellField, text: string): string | null {
  const blank = text.trim() === '';
  switch (field) {
    case 'code':
      return matches(inputShapes.code, text) ? null : inputShapes.code.message;
    case 'modifiers': {
      const all = text.split(/[\s,]+/).filter((m) => m !== '');
      return all.length <= inputShapes.modifier.most &&
        all.every((m) => matches(inputShapes.modifier, m))
        ? null
        : inputShapes.modifier.message;
    }
    case 'units':
      return blank || holds(inputShapes.units, plain(text)) ? null : inputShapes.units.message;
    case 'rentalMonth':
    case 'patients':
      return blank || holds(inputShapes[field], text) ? null : inputShapes[field].message;
    case 'charge':
      return blank || matches(inputShapes.money, money(text)) ? null : inputShapes.money.message;
    case 'zip':
    case 'state':
    case 'ccn':
      return blank || matches(inputShapes[field], text) ? null : inputShapes[field].message;
  }
}

const dateBasisNames: Readonly<Record<string, string>> = {
  provisional: 'with earlier rates',
  referenceDate: 'with earlier rates',
  requestedDate: 'on the date of service',
};

/**
 * One bulk job (BULK-01, BULK-11): its progress; in review, the claims that need attention, editable, and Price all;
 * once complete, the summary with status charts that filter the table, the paged results and the downloads. Delete
 * job removes its inputs and results at once (BULK-05).
 */
@Component({
  selector: 'app-job-page',
  imports: [Leave, NgTemplateOutlet, ReadFailed, Reconciliation, RouterLink, Status, Typed],
  styleUrl: './jobs.scss',
  templateUrl: './job-page.html',
})
export class JobPage implements OnInit {
  readonly id = input.required<string>();

  private readonly api = inject(JobsApi);
  private readonly router = inject(Router);
  private readonly worksheet = inject(WorksheetStore);
  private readonly document = inject(DOCUMENT);

  protected readonly job = signal<Schemas['JobBody'] | null>(null);
  protected readonly missing = signal(false);
  protected readonly failed = signal(false);
  protected readonly summary = signal<Schemas['JobSummary'] | null>(null);
  /**
   * Whether the job checks a payment (RCN-01): its comparison then comes before the estimates. Settled when the page
   * opens, so that nothing changes places under a person who attaches or deletes an 835 here.
   */
  protected readonly checking = signal(false);
  private readonly rules = inject(RuleNames);
  private readonly found = signal<readonly Schemas['JobLineResult'][]>([]);
  protected readonly rows = computed(() =>
    this.found().map((l) => resultRow(l, (rule) => this.rules.name(rule))),
  );
  /** How far reading the lines got: an empty table says that, and "no line matches" only once they were read. */
  protected readonly lines = signal<'reading' | 'read' | 'failed'>('reading');
  protected readonly filter = signal<ResultFilter>({});
  /** Every column of the CSV download, or only the claim, code, status and amounts (BULK-11). */
  protected readonly allColumns = signal(false);
  protected readonly flagged = signal<readonly Schemas['JobClaimBody'][]>([]);
  protected readonly skipped = signal<readonly Schemas['SkippedRow'][]>([]);
  protected readonly moreFlagged = signal<number | null>(null);
  protected readonly moreSkipped = signal<number | null>(null);
  protected readonly editing = signal<{
    claim: number;
    lines: EditLine[];
    choices: readonly Choice[];
    /** Whether its lines have a hospital's CCN to confirm. */
    asksCcn: boolean;
  } | null>(null);
  /** Whether the hospitals' claims shown have any CCN to confirm, or only ones to enter; null without such a claim. */
  protected readonly ccns = computed(() => {
    const hospital = this.flagged().filter(hasCcn);
    return hospital.length === 0 ? null : hospital.some((c) => ccnOf(c) !== '') ? 'found' : 'none';
  });
  /** Whether the open claim's fields hold anything not saved. */
  private readonly typed = signal(false);
  private asOpened = '';
  protected readonly unsaved = computed(() => {
    const open = this.editing();
    return open && this.typed() ? [`Claim ${String(open.claim)}`] : [];
  });
  private readonly leave = viewChild.required(Leave);
  /** The edit table's columns after the line's number. */
  protected readonly columns = computed(
    () => 7 + (this.editing()?.asksCcn ? 1 : 0) + (this.editing()?.choices.length ?? 0),
  );
  protected readonly notice = signal<string | null>(null);
  /** Each cell checked when it is left and on Save, with the server's rules and messages (DSN-09). */
  protected readonly checks = new FieldChecks((id) => {
    const [, line, field] = /^edit-(\d+)-(\w+)$/.exec(id) ?? [];
    const edited = this.editing()?.lines.find((l) => String(l.line) === line);
    return edited ? cellProblem(field as CellField, edited[field as CellField]) : null;
  });
  protected readonly busy = signal(false);
  protected readonly traces = signal(false);
  /** The cursor of each page shown so far; the last is the current page's. */
  private readonly cursors = signal<readonly (string | null)[]>([null]);
  protected readonly next = signal<string | null>(null);
  protected readonly pageNumber = computed(() => this.cursors().length);
  /** How many lines the filter leaves, as its first page says. */
  private readonly matching = signal(0);
  /** Which of them the page shows, "1 to 10 of 137 lines": on paper too, where the rest are not. */
  protected readonly position = computed(() => {
    const first = (this.pageNumber() - 1) * resultsPage + 1;
    return `${positionText(first, this.found().length, this.matching())} lines`;
  });

  protected readonly when = when;
  protected readonly stateName = stateName;
  protected readonly formatName = formatName;
  protected readonly stateKind = stateKind;
  protected readonly statusName = statusName;
  protected readonly rowKind = rowKind;
  protected readonly rowStatus = rowStatus;
  protected readonly flaggedClaims = flaggedClaims;
  protected readonly reasonChoice = reasonChoice;
  protected readonly outcomes = [
    'priced',
    'provisional',
    'denied',
    'noAllowedAmount',
    'paidAtCost',
    'unavailable',
  ] as const;
  protected readonly dollars = dollars;
  private readonly linesHeading = viewChild<ElementRef<HTMLElement>>('linesHeading');
  private readonly linesBox = viewChild<ElementRef<HTMLElement>>('linesBox');
  private readonly priceAllButton = viewChild<ElementRef<HTMLElement>>('priceAllButton');
  protected readonly partial = partial;
  protected readonly statusKind = statusKind;
  protected readonly systemName = systemName;
  protected readonly chargeReviewName = chargeReviewName;
  protected readonly choiceNames: Readonly<Record<Choice, string>> = {
    rentalMonth: 'Rental month',
    patients: 'Patients on the trip',
  };
  protected readonly countOf = countOf;
  protected readonly Number = Number;

  /** The status bars (DSN-08): each count is labeled as claims or lines, and its bar is as long as its share. */
  protected readonly bars = computed(() => {
    const s = this.summary();
    return s
      ? barsOf(s).map((b) => ({
          ...b,
          filters: b.status !== 'skipped' && b.status !== 'otherInsurer',
        }))
      : [];
  });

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
    this.failed.set(false);
    let job: Schemas['JobBody'];
    try {
      job = await firstValueFrom(this.api.get(this.id()));
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 404) {
        this.missing.set(true);
      } else {
        this.failed.set(true);
      }
      return;
    }
    if (this.job() === null) {
      this.checking.set(Number(job.remittances) > 0);
    }
    this.job.set(job);
    switch (job.state) {
      case 'validating':
      case 'queued':
      case 'running':
        // Progress, every 5 seconds while it changes.
        this.timer = setTimeout(() => void this.read(), 5000);
        break;
      case 'review':
        await Promise.all([this.readReviewAgain(), this.readSkipped(0)]);
        break;
      case 'complete':
        await Promise.all([this.readResults(), this.readSkipped(0)]);
        break;
    }
  }

  private stopPolling(): void {
    if (this.timer) {
      clearTimeout(this.timer);
      this.timer = null;
    }
  }

  // An 837I job lists every claim, so the reviewer can confirm each CCN found from the billing provider's NPI (EDI-02).
  private async reviewPage(
    after: number,
  ): Promise<{ claims: readonly Schemas['JobClaimBody'][]; next: number | null }> {
    const flaggedOnly = this.job()?.format !== '837i';
    const page = await firstValueFrom(this.api.claims(this.id(), after, flaggedOnly));
    return { claims: page.claims, next: page.next === null ? null : Number(page.next) };
  }

  /**
   * The claims shown so far, read again: past the first page too, and shown only once all are read, so that none moves
   * away from the person at it.
   */
  private async readReviewAgain(): Promise<void> {
    const last = this.flagged().at(-1)?.claim;
    let { claims, next } = await this.reviewPage(0);
    while (last !== undefined && next !== null && next < Number(last)) {
      const page = await this.reviewPage(next);
      claims = [...claims, ...page.claims];
      next = page.next;
    }
    this.flagged.set(claims);
    this.moreFlagged.set(next);
  }

  /** The skipped claims that need a correction, a page at a time (BULK-02); another insurer's are only counted. */
  protected async readSkipped(after: number): Promise<void> {
    const page = await firstValueFrom(this.api.skipped(this.id(), after));
    this.skipped.set(after === 0 ? page.skipped : [...this.skipped(), ...page.skipped]);
    this.moreSkipped.set(page.next === null ? null : Number(page.next));
  }

  protected async moreClaims(): Promise<void> {
    const after = this.moreFlagged();
    if (after !== null) {
      const page = await this.reviewPage(after);
      this.flagged.set([...this.flagged(), ...page.claims]);
      this.moreFlagged.set(page.next);
    }
  }

  private async readResults(): Promise<void> {
    this.summary.set(await firstValueFrom(this.api.summary(this.id())));
    this.cursors.set([null]);
    await this.readPage(null);
  }

  private async readPage(after: string | null): Promise<void> {
    try {
      const page = await firstValueFrom(this.api.results(this.id(), after, this.filter()));
      this.found.set(page.lines);
      this.next.set(page.next);
      if (page.total !== null) {
        this.matching.set(Number(page.total));
      }
      this.lines.set('read');
      // Where the table scrolls in a box, other lines start at their first.
      this.linesBox()?.nativeElement.scrollTo({ top: 0, behavior: 'instant' });
    } catch {
      // The lines on the screen may belong to another filter, so they go.
      this.found.set([]);
      this.next.set(null);
      this.lines.set('failed');
    }
  }

  /** Selecting a bar shows the lines of its status; selecting it again shows every line (DSN-08). */
  protected async chooseBar(status: string): Promise<void> {
    const current = this.filter();
    const chosen =
      status === 'flagged'
        ? current.flagged === true
        : current.outcome === status && current.flagged === undefined;
    await this.setFilter(
      chosen ? {} : status === 'flagged' ? { flagged: true } : { outcome: status },
    );
    // What it chose is in the lines: brought into view where they are out of sight.
    if (!startsInView(this.linesHeading()?.nativeElement, this.linesBox()?.nativeElement)) {
      this.toFirstLine();
    }
  }

  protected barPressed(status: string): boolean {
    const f = this.filter();
    return status === 'flagged'
      ? f.flagged === true
      : f.outcome === status && f.flagged === undefined;
  }

  protected showAllColumns(event: Event): void {
    this.allColumns.set((event.target as HTMLInputElement).checked);
  }

  protected async filterBy(event: Event, part: 'outcome' | 'flagged' | 'reason'): Promise<void> {
    const value = (event.target as HTMLSelectElement).value;
    const next: Record<string, unknown> = { ...this.filter() };
    if (part === 'flagged') {
      next['flagged'] = value === '' ? undefined : value === 'true';
    } else {
      next[part] = value === '' ? undefined : value;
    }
    await this.setFilter(next);
  }

  private async setFilter(filter: ResultFilter): Promise<void> {
    this.filter.set(filter);
    this.cursors.set([null]);
    await this.readPage(null);
  }

  protected async nextPage(): Promise<void> {
    const next = this.next();
    if (next) {
      this.cursors.set([...this.cursors(), next]);
      await this.readPage(next);
      this.toFirstLine();
    }
  }

  protected async previousPage(): Promise<void> {
    const cursors = this.cursors().slice(0, -1);
    if (cursors.length > 0) {
      this.cursors.set(cursors);
      await this.readPage(cursors[cursors.length - 1] ?? null);
      this.toFirstLine();
    }
  }

  /** Another page starts at its first line, for the eye and for the keyboard. */
  private toFirstLine(): void {
    bringIntoView(this.linesHeading()?.nativeElement, 'start');
  }

  /** Whether what was typed may be dropped: asked before the page is left (DSN-09). */
  mayLeave(): boolean | Promise<boolean> {
    return this.leave().ask();
  }

  protected async edit(claim: Schemas['JobClaimBody']): Promise<void> {
    const open = `claim ${String(this.editing()?.claim)}`;
    const close = await this.leave().ask({
      heading: `Close ${open} without saving?`,
      text: `What you typed in ${open} is not saved. Closing it drops that.`,
      stay: 'Keep editing',
      go: 'Close without saving',
    });
    if (!close) {
      return;
    }
    this.notice.set(null);
    this.checks.clear();
    this.editing.set({
      claim: Number(claim.claim),
      lines: claim.lines.map((l) => ({
        line: Number(l.line),
        code: l.fields.code ?? '',
        modifiers: (l.fields.modifiers ?? []).join(' '),
        units: l.fields.units ?? '',
        dateOfService: l.fields.dateOfService ?? '',
        zip: l.fields.zip ?? '',
        state: l.fields.state ?? '',
        charge: l.fields.charge ?? '',
        rentalMonth: l.fields.rentalMonth?.toString() ?? '',
        asksMonth:
          l.flag?.input === 'rentalMonth' || (l.fields.rentalRule ?? null) !== null
            ? { code: l.fields.code ?? '', rule: l.flag?.rule ?? l.fields.rentalRule ?? null }
            : null,
        patients: l.fields.patients?.toString() ?? '',
        ccn: l.fields.ccn ?? '',
      })),
      choices: choices(claim),
      asksCcn: hasCcn(claim),
    });
    this.asOpened = JSON.stringify(this.editing()?.lines);
    this.typed.set(false);
    // The button is gone, so the keyboard goes on in the first field.
    const first = claim.lines[0];
    this.focusOn(() => document.getElementById(`edit-${String(first.line)}-code`));
  }

  protected cancel(): void {
    const claim = this.editing()?.claim;
    this.editing.set(null);
    this.backTo(claim);
  }

  /**
   * Back from an edit: at the claim's button, or, once nothing in it needs review, at that of the claim that took its
   * place, and at Price all when none is left.
   */
  private backTo(claim: number | undefined): void {
    const [listed, at] = [this.flagged(), Number(claim)];
    const next = listed.find((c) => Number(c.claim) >= at) ?? listed.at(-1);
    this.focusOn(
      () =>
        document.getElementById(`edit-claim-${String(next?.claim)}`) ??
        this.priceAllButton()?.nativeElement,
    );
  }

  private focusOn(target: () => HTMLElement | null | undefined): void {
    afterLayout(() => {
      bringIntoView(target(), 'nearest');
    });
  }

  protected type(
    line: EditLine,
    field: keyof Omit<EditLine, 'line' | 'asksMonth'>,
    event: Event,
  ): void {
    line[field] = (event.target as HTMLInputElement).value;
    this.typed.set(JSON.stringify(this.editing()?.lines) !== this.asOpened);
    if (field !== 'dateOfService') {
      this.checks.typed(this.cellId(line, field));
    }
  }

  /**
   * How to ask for a line's rental month (BULK-01); null for a line that is not rented by the month, or has another code
   * now: its months are not known here, so none is saved, and saving asks when it needs one.
   */
  protected rental(line: EditLine): RentalMonth | null {
    const asked = line.asksMonth;
    return asked && line.code.trim().toUpperCase() === asked.code
      ? rentalMonth(line.rentalMonth, line.modifiers.split(/[\s,]+/), asked.rule)
      : null;
  }

  protected cellId(line: EditLine, field: CellField): string {
    return `edit-${String(line.line)}-${field}`;
  }

  /** Saves the edits to the pending inputs; each changed field keeps the value first read (BULK-01, EXP-09). */
  protected async save(): Promise<void> {
    const editing = this.editing();
    if (!editing) {
      return;
    }
    const text = (v: string) => (v.trim() === '' ? null : v.trim());
    const whole = (v: string) => (v.trim() === '' ? null : Number(v.trim()));
    const fields: CellField[] = [
      'code',
      'modifiers',
      'units',
      'zip',
      'state',
      'charge',
      ...(editing.asksCcn ? (['ccn'] as const) : []),
      ...editing.choices,
    ];
    if (!this.checks.all(editing.lines.flatMap((l) => fields.map((f) => this.cellId(l, f))))) {
      return;
    }
    const body: Schemas['JobReviewBody'] = {
      priceAll: null,
      claims: [
        {
          claim: editing.claim,
          lines: editing.lines.map((l) => ({
            line: l.line,
            fields: {
              code: l.code.trim().toUpperCase(),
              modifiers: l.modifiers
                .split(/[\s,]+/)
                .filter((m) => m !== '')
                .map((m) => m.toUpperCase()),
              units: text(plain(l.units)),
              dateOfService: text(l.dateOfService),
              zip: text(l.zip),
              state: text(l.state)?.toUpperCase() ?? null,
              charge: text(money(l.charge)),
              rentalMonth: this.rental(l) ? whole(l.rentalMonth) : null,
              patients: whole(l.patients),
              ccn: text(l.ccn)?.toUpperCase() ?? null,
            },
          })),
        },
      ],
    };
    if (await this.send(body, 'The edits could not be saved.')) {
      this.editing.set(null);
      this.notice.set(`Claim ${String(editing.claim)} saved.`);
      this.backTo(editing.claim);
    }
  }

  protected async priceAll(): Promise<void> {
    const open = `claim ${String(this.editing()?.claim)}`;
    const price = await this.leave().ask({
      heading: `Price all without saving ${open}?`,
      text: `What you typed in ${open} is not saved, so it is priced as it was. Once pricing starts, no claim in this job can be edited.`,
      stay: 'Keep editing',
      go: 'Price without saving',
    });
    if (!price) {
      return;
    }
    this.editing.set(null);
    this.notice.set(null);
    if (await this.send({ claims: null, priceAll: true }, 'The job could not be queued.')) {
      // The button is gone with the review, so the keyboard goes on from the top, where the job says how far it is.
      this.focusOn(() => document.getElementById('job-title'));
    }
  }

  private async send(body: Schemas['JobReviewBody'], failure: string): Promise<boolean> {
    this.busy.set(true);
    try {
      await firstValueFrom(this.api.review(this.id(), body));
      await this.read();
      return true;
    } catch (error) {
      const problem =
        error instanceof HttpErrorResponse
          ? (error.error as { detail?: unknown; errors?: unknown } | null)
          : null;
      this.notice.set(typeof problem?.detail === 'string' ? problem.detail : failure);
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  /** Opens a claim as a worksheet: a separate estimate in page memory, still upload-marked (BULK-01, WS-05). */
  protected async open(claim: number): Promise<void> {
    if (
      this.worksheet.worksheet().lines.length > 0 &&
      !this.document.defaultView?.confirm(`Replace the worksheet with claim ${String(claim)}?`)
    ) {
      return;
    }
    const page = await firstValueFrom(this.api.claims(this.id(), claim - 1, false, 1));
    const found = page.claims.find((c) => Number(c.claim) === claim);
    const restricted = found ? restrictedLines(found) : null;
    if (found?.lines.every((l) => l.restriction)) {
      this.notice.set(restricted);
      return;
    }
    if (restricted && !this.document.defaultView?.confirm(`${restricted} Open the rest?`)) {
      return;
    }
    const mixed = found ? mixedProviderTypes(found) : null;
    if (mixed && !this.document.defaultView?.confirm(`${mixed} Open it anyway?`)) {
      return;
    }
    if (found) {
      this.worksheet.openUpload(claimWorksheet(found, this.job()?.qpStatus));
      await this.router.navigate(['/']);
    }
  }

  protected async download(file: Download): Promise<void> {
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

  /** Delete job: it is gone at once, and pricing stops; what is kept for it is removed within minutes (BULK-05). */
  protected async remove(): Promise<void> {
    if (
      !this.document.defaultView?.confirm(
        'Delete this job, with its inputs and results? This cannot be undone.',
      )
    ) {
      return;
    }
    try {
      await firstValueFrom(this.api.delete(this.id()));
      this.editing.set(null);
      await this.router.navigate(['/jobs']);
    } catch {
      this.notice.set('The job could not be deleted. Try again.');
    }
  }

  protected dateBasis(basis: string, referenceDate?: string | null): string {
    return referenceDate
      ? `with earlier rates, as of ${referenceDate}`
      : (dateBasisNames[basis] ?? basis);
  }
}
