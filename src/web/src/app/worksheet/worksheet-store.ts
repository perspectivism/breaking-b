import { HttpErrorResponse } from '@angular/common/http';
import { DOCUMENT, Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import type { Subscription } from 'rxjs';
import { Api, type Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { inputShapes } from '../core/input-shapes';
import { Loads, loadFailure, loadOutcome, loadReason } from '../core/loads';
import { Drafts } from './drafts';
import { type History, record, redo, start, undo } from './history';
import {
  type Accepted,
  blankLine,
  emptyWorksheet,
  type FieldProblem,
  hasArea,
  hasUploadMarks,
  inSetting,
  type LineDraft,
  markers,
  matches,
  nextClaim,
  nextLine,
  normalize,
  problems,
  referenceDates,
  repriced,
  request,
  setCode,
  setLine,
  today,
  wholeDate,
  type Worksheet,
} from './model';

/** What the last successful request returned: an estimate, or Estimate unavailable (RES-04). */
export type Outcome =
  | { readonly kind: 'priced'; readonly result: Schemas['PriceResponse'] }
  | { readonly kind: 'unpriced'; readonly result: Schemas['UnpricedBody'] };

/** A load started from the worksheet: what to say, whether it is still running, and why releases did not load. */
export interface DataLoad {
  readonly text: string;
  readonly busy: boolean;
  readonly reasons: readonly string[];
}

export interface Priced {
  /** The inputs that produced it. */
  readonly worksheet: Worksheet;
  readonly outcome: Outcome;
  /** Line ID in the request, by line key. */
  readonly ids: ReadonlyMap<string, string>;
}

/** The inputs a line needs, and why (WS-02), for the code, modifiers and date they were asked for. */
export interface LineNeeds {
  readonly asked: string;
  readonly inputs: Schemas['LineInputs'] | 'loading' | 'failed';
}

/** A line removed since the last price, offered back under the lines until pricing succeeds (WS-07). */
export interface Removed {
  readonly line: LineDraft;
  readonly index: number;
}

interface FieldError {
  readonly field: string;
  readonly message: string;
}

/** A problem-details body (API-03), read as untrusted. */
interface Problem {
  readonly reason?: unknown;
  readonly detail?: unknown;
  readonly errors?: readonly FieldError[];
}

/**
 * The worksheet (WS-01..07): edits as whole values with undo, the last priced inputs and their estimate,
 * one request at a time, and the tab's draft. Lives as long as the page.
 */
@Injectable({ providedIn: 'root' })
export class WorksheetStore {
  private readonly api = inject(Api);
  private readonly loads = inject(Loads);
  private readonly account = inject(AccountService);
  private readonly drafts = inject(Drafts);

  private readonly history = signal<History<Worksheet>>(start(emptyWorksheet));
  private readonly removedLines = signal<readonly Removed[]>([]);
  /** Reference dates accepted from an offer (ENG-12), sent with each price until the user stops them. */
  private readonly accepted = signal<readonly Accepted[]>([]);
  private request: { id: number; subscription: Subscription } | null = null;
  private requests = 0;
  private restoredFor: string | null = null;
  /** The field being typed in: keystrokes in one field make one undo step. */
  private typing: string | null = null;

  readonly worksheet = computed(() => this.history().present);
  readonly priced = signal<Priced | null>(null);
  /** Lines a result offered a typed rate for, by key, with its payment system (ENG-13). Page memory only. */
  readonly rateOffers = signal<ReadonlyMap<string, string>>(new Map());
  /** Why the last priced estimate did not use a line's rate, by key: its reason code and text. */
  readonly refusedRates = computed(() => {
    const priced = this.priced();
    const refused = new Map<string, Schemas['LineReason']>();
    if (priced) {
      const keys = new Map([...priced.ids].map(([key, id]) => [id, key]));
      // An unpriced reply says why a rate was not used too (ENG-13).
      for (const r of priced.outcome.result.refusedRates ?? []) {
        const key = keys.get(r.line);
        if (key) {
          refused.set(key, r);
        }
      }
    }
    return refused;
  });
  readonly inFlight = signal(false);
  /** Why the last request failed; the draft and history are kept. */
  readonly failure = signal<string | null>(null);
  /** Errors the server named, by line key (or null) and field. */
  readonly serverProblems = signal<readonly FieldProblem[]>([]);
  /** Moves on when an answer could not be priced because a field is wrong, so the page shows which. */
  readonly blocked = signal(0);
  readonly restored = signal(false);
  /** An estimate a Price asked to show has arrived: the results bring it into view and take it (WS-07). */
  readonly revealPending = signal(false);
  private revealNext = false;
  /** Whether the worksheet was just cleared, so Undo can bring it back. */
  readonly cleared = signal(false);
  /** Whether Undo just brought the worksheet back, said in its place until the next edit, price, clear or leaving the page. */
  readonly undone = signal(false);
  private clearedFrom: {
    history: History<Worksheet>;
    priced: Priced | null;
    accepted: readonly Accepted[];
    changedAmounts: ReadonlySet<string>;
    removedLines: readonly Removed[];
    sequence: string[];
    national: boolean;
  } | null = null;
  /** Unedited lines whose amounts changed at the last reprice, by key (WS-07). */
  readonly changedAmounts = signal<ReadonlySet<string>>(new Set());
  /** Whether provisional estimates as of reference dates are requested (ENG-12). */
  readonly provisional = computed(() => this.accepted().length > 0);
  readonly needs = signal<ReadonlyMap<string, LineNeeds>>(new Map());
  /** Each code's descriptions on a date of service, from search, while the page is open (DESC-01). */
  private readonly found = signal<ReadonlyMap<string, Schemas['SearchItem']>>(new Map());

  /** A code's descriptions on a line's date of service, whose edition words it (CPT-03); today's without a whole date. */
  item(code: string, date: string | null | undefined): Schemas['SearchItem'] | undefined {
    return this.found().get(described(normalize(inputShapes.code, code), date));
  }
  /** The date search looks codes up for: the first line's date of service, or today. */
  readonly searchDate = computed(() => {
    const date = this.worksheet().lines[0]?.dateOfService ?? '';
    return wholeDate(date) ? date : today();
  });
  /** Whether that date came from an upload: it is then never sent to AI or web search (WS-05, BULK-08). */
  readonly searchDateMarked = computed(
    () => this.worksheet().lines[0]?.uploadMarked.includes('dateOfService') ?? false,
  );

  readonly markers = computed(() => markers(this.worksheet(), this.priced()?.worksheet ?? null));
  /** The person chose national rates for want of a ZIP code (WS-01). Page memory only, until the next claim. */
  readonly national = signal(false);
  /** Typed identifiers CMS's list does not have, as the search boxes report them (PS-06, WS-01). */
  readonly unknownPlaces = signal<Readonly<Partial<Record<'cbsa' | 'ccn', string>>>>({});
  /** The place box, in use, that holds one. */
  readonly unknownPlace = computed(() => {
    const ws = this.worksheet();
    const unknown = this.unknownPlaces();
    const holds = (field: 'cbsa' | 'ccn') =>
      unknown[field] !== undefined && ws[field].trim().toUpperCase() === unknown[field];
    if (ws.setting === 'outpatientHospital' && holds('ccn')) {
      return 'ccn' as const;
    }
    return hasArea(ws.setting) && holds('cbsa') ? ('cbsa' as const) : null;
  });
  /** Whether a line has nowhere to be priced for: where a service was given changes most rates (WS-01). */
  readonly wantsZip = computed(() => {
    const ws = this.worksheet();
    // A hospital or an area found for the facility is a place of its own.
    const placed =
      (ws.setting === 'outpatientHospital' &&
        matches(inputShapes.ccn, normalize(inputShapes.ccn, ws.ccn))) ||
      (hasArea(ws.setting) && matches(inputShapes.cbsa, ws.cbsa));
    return (
      !placed &&
      !this.national() &&
      ws.zip.trim() === '' &&
      ws.state.trim() === '' &&
      ws.lines.some((l) => l.zip.trim() === '')
    );
  });
  readonly problems = computed((): readonly FieldProblem[] => [
    ...(this.wantsZip()
      ? [
          {
            field: 'zip' as const,
            line: null,
            message:
              'Enter the ZIP code where the service is given or, for equipment, where the patient lives.',
          },
        ]
      : []),
    ...problems(this.worksheet()),
    ...this.unknownProblem(),
  ]);
  private readonly unknownProblem = computed((): readonly FieldProblem[] => {
    const field = this.unknownPlace();
    return field === null || problems(this.worksheet()).some((p) => p.field === field)
      ? []
      : [
          {
            field,
            line: null,
            message:
              field === 'ccn'
                ? 'CMS lists no hospital with this number. Choose one from the list.'
                : 'CMS lists no area with this number. Choose a county from the list.',
          },
        ];
  });
  readonly canUndo = computed(() => this.history().past.length > 0);
  readonly canRedo = computed(() => this.history().future.length > 0);
  /** Price claim before the first result, Reprice claim after (WS-07). */
  readonly action = computed(() => (this.priced() ? 'Reprice claim' : 'Price claim'));
  readonly current = computed(() => !!this.priced() && !this.markers().pending);
  readonly removed = computed(() => {
    const present = new Set(this.worksheet().lines.map((l) => l.key));
    return this.removedLines().filter((r) => !present.has(r.line.key));
  });
  /** Whether leaving the page loses edits nothing else keeps: upload-marked or unsaved input (WS-07). */
  readonly leaveWarning = computed(
    () =>
      this.worksheet().lines.length > 0 &&
      (hasUploadMarks(this.worksheet()) || !this.drafts.available),
  );

  constructor() {
    // The draft follows the account: restored once it is known, saved on every edit, cleared on sign-out.
    effect(() => {
      const state = this.account.state();
      untracked(() => {
        if (state.kind === 'signedIn' && this.restoredFor !== state.id) {
          this.restoredFor = state.id;
          const draft = this.drafts.restore(state.id);
          this.reset(draft ?? emptyWorksheet);
          this.restored.set(!!draft);
        } else if (state.kind === 'signedOut') {
          this.restoredFor = null;
          this.reset(emptyWorksheet);
        }
      });
    });
    effect(() => {
      const worksheet = this.worksheet();
      const state = untracked(() => this.account.state());
      if (state.kind === 'signedIn' && this.restoredFor === state.id) {
        this.drafts.save(state.id, worksheet);
      }
    });
    effect(() => {
      this.ask(this.worksheet().lines, this.worksheet().setting);
    });
    effect(() => {
      this.describe(this.worksheet().lines);
    });
    // What each line needs may differ with data loaded on any page: every line asks again, keeping the fields shown
    // until the answers come.
    const loadedBefore = untracked(() => this.loads.loaded());
    effect(() => {
      if (this.loads.loaded() > loadedBefore) {
        untracked(() => {
          this.answered.clear();
          this.stale = true;
          this.ask(this.worksheet().lines, this.worksheet().setting);
        });
      }
    });
    inject(DOCUMENT).defaultView?.addEventListener('beforeunload', (event) => {
      if (this.leaveWarning()) {
        event.preventDefault();
      }
    });
  }

  /**
   * Records an edit. Ignored while a request is in flight: inputs are locked. Edits with the same typing key
   * in a row, such as keystrokes in one field, make one undo step.
   */
  edit(change: (worksheet: Worksheet) => Worksheet, typing: string | null = null): void {
    if (this.inFlight()) {
      return;
    }
    const merge = typing !== null && typing === this.typing && this.history().past.length > 0;
    const before = this.worksheet();
    const after = change(before);
    // An edit that changes nothing, such as a date filled again with the same value, makes no undo step, and what is
    // typed after it starts a step of its own rather than joining an earlier one.
    if (!merge && same(after, before)) {
      this.typing = null;
      return;
    }
    this.typing = typing;
    for (const line of before.lines) {
      // A blank line, such as one a paste fills in place of, is not offered back.
      if (!blankLine(line) && !after.lines.some((l) => l.key === line.key)) {
        const index = before.lines.indexOf(line);
        this.removedLines.update((r) => [
          ...r.filter((x) => x.line.key !== line.key),
          { line, index },
        ]);
      }
    }
    // Typing that ends where its step began, such as text typed then deleted, leaves no step; the next key starts one.
    const h = this.history();
    const back = h.past.at(-1);
    if (merge && after !== h.present && back !== undefined && same(after, back)) {
      this.history.set({ past: h.past.slice(0, -1), present: back, future: [] });
      this.typing = null;
    } else {
      this.history.set(
        merge ? (after === h.present ? h : { ...h, present: after, future: [] }) : record(h, after),
      );
    }
    this.follow();
    this.restored.set(false);
    this.serverProblems.set([]);
    this.undone.set(false);
    // A ZIP code or setting typed after Clear worksheet keeps its Undo; a line added ends it.
    if (after.lines.length > 0) {
      this.clearedFrom = null;
      this.cleared.set(false);
    }
  }

  undo(): void {
    if (!this.inFlight()) {
      this.typing = null;
      this.undone.set(false);
      this.step(undo, (_, priced) => priced);
    }
  }

  redo(): void {
    if (!this.inFlight()) {
      this.typing = null;
      this.undone.set(false);
      this.step(redo, (line) => line);
    }
  }

  /**
   * Moves through history. A priced line it takes away is offered back in a note, as a removal is, in place of an older
   * note for it: an Undo walked back past its adding, so as it was priced; a Redo removes it again, so as it stood.
   */
  private step(
    move: (h: History<Worksheet>) => History<Worksheet>,
    offer: (line: LineDraft, priced: LineDraft) => LineDraft,
  ): void {
    const before = this.worksheet();
    this.history.update(move);
    const after = this.worksheet();
    const priced = this.priced()?.worksheet.lines ?? [];
    before.lines.forEach((line, index) => {
      const was = priced.find((l) => l.key === line.key);
      if (was && !after.lines.some((l) => l.key === line.key)) {
        this.removedLines.update((r) => [
          ...r.filter((x) => x.line.key !== line.key),
          { line: offer(line, was), index },
        ]);
      }
    });
    this.follow();
  }

  /** Ends a typing step, so the next keystroke starts a new one. */
  settle(): void {
    this.typing = null;
  }

  /** Adds a code chosen in search: into an empty line if there is one, else as a new line. */
  addFromSearch(item: Schemas['SearchItem']): void {
    this.found.update((f) => new Map(f).set(described(item.code, this.searchDate()), item));
    this.addCode(item.code);
  }

  /** Adds a code, such as one web lookup found (AI-04): priced only if Medicare data for the date has it. */
  addCode(code: string): void {
    const empty = this.worksheet().lines.find((l) => l.code.trim() === '');
    this.edit((ws) =>
      empty
        ? setCode(ws, empty.key, code)
        : { ...ws, lines: [...ws.lines, nextLine(ws, { code })] },
    );
  }

  /** A load a result's next step started, followed until it ends (ING-23). Page memory only. */
  readonly dataLoad = signal<DataLoad | null>(null);

  /**
   * **Load data and reprice** (ING-23): asks for the releases the step names, follows the load, and prices again once
   * any of them loaded. Only the catalog's own load request is sent.
   */
  async loadAndReprice(step: Schemas['NextStepBody']): Promise<void> {
    const ids = step.request?.body.releaseIds ?? [];
    if (
      step.action !== 'load' ||
      step.request?.method !== 'POST' ||
      step.request.path !== '/api/v1/catalog/loads' ||
      ids.length === 0
    ) {
      return;
    }
    await this.loadData(ids);
  }

  /** Loads releases, follows the load, and reprices a priced worksheet once any of them loaded (ING-23, SRCH-02). */
  async loadData(ids: readonly string[]): Promise<void> {
    if (ids.length === 0 || this.dataLoad()?.busy) {
      return;
    }
    this.dataLoad.set({ text: 'Asking to load the Medicare data…', busy: true, reasons: [] });
    const show = (status: Schemas['LoadStatusBody']) => {
      this.dataLoad.set({
        text: loadOutcome(status),
        busy: status.status === 'loading',
        reasons: [
          ...new Set(
            status.releases
              .filter((r) => r.status === 'refused' || r.status === 'failed')
              .map(loadReason),
          ),
        ],
      });
    };
    try {
      const end = await this.loads.follow(ids, show);
      if ((end.status === 'complete' || end.status === 'partial') && this.priced()) {
        // Reported beside the load when the reprice ends; focus stays where the person is. One that cannot start, fails
        // or is canceled is left to them; with no lines there is nothing to reprice.
        const loaded = this.dataLoad()?.text ?? '';
        if (this.price()) {
          this.afterLoad = loaded;
        } else if (this.worksheet().lines.length > 0) {
          this.repriced(loaded, false);
        }
      }
    } catch (error) {
      this.dataLoad.set({ text: loadFailure(error), busy: false, reasons: [] });
    }
  }

  /** The load note's text while the reprice after it runs. */
  private afterLoad: string | null = null;

  private repriced(loaded: string, done: boolean): void {
    this.afterLoad = null;
    this.dataLoad.update(
      (d) =>
        d && {
          ...d,
          text: `${loaded} ${done ? 'Repriced with it.' : 'Choose Reprice to use it.'}`,
        },
    );
  }

  /** Shows a line's rate field for the payment system a result named (ENG-13). */
  offerRate(key: string, system: string): void {
    this.rateOffers.update((offers) => new Map(offers).set(key, system));
  }

  /** Sets a line's typed rate, for the payment system the result named, if it named one. */
  setRate(key: string, amount: string): void {
    const line = this.worksheet().lines.find((l) => l.key === key);
    const system = this.rateOffers().get(key) || line?.rateSystem || '';
    this.edit(
      (ws) => setLine(ws, key, { suppliedRate: amount, rateSystem: system }),
      `suppliedRate:${key}`,
    );
  }

  /** Sets the payment system a line's rate is for, when the result could not name one. */
  setRateSystem(key: string, system: string): void {
    this.edit((ws) => setLine(ws, key, { rateSystem: system }));
  }

  /** A web lookup the results asked for: the lines and fields, previewed before anything is sent (AI-04). */
  readonly lookup = signal<readonly Schemas['LookupItemBody'][] | null>(null);

  openLookup(items: readonly Schemas['LookupItemBody'][]): void {
    this.lookup.set(items);
  }

  closeLookup(): void {
    this.lookup.set(null);
  }

  /**
   * **Use this rate** (ENG-13): a web lookup finding's rate prices a separate, labeled estimate; an empty ID stops
   * using it. A typed rate on the line gives way to it. Prices again, without a new lookup (WS-07).
   */
  useFinding(key: string, id: string): void {
    this.edit((ws) => setLine(ws, key, { rateFinding: id, suppliedRate: '', rateSystem: '' }));
    this.price();
  }

  /** The modifiers any one of which would let a line be priced: those its code needs while it has none (RES-04). */
  modifierFixes(key: string | null): readonly string[] {
    const line = this.worksheet().lines.find((l) => l.key === key);
    const inputs = key ? this.needs().get(key)?.inputs : undefined;
    return line?.modifiers.length === 0 && typeof inputs === 'object'
      ? (inputs.required.find((i) => i.input === 'modifiers')?.choices ?? [])
      : [];
  }

  /** Adds a modifier a result asked for and prices again, in one step. */
  addModifier(key: string, modifier: string): void {
    this.edit((ws) => setLine(ws, key, { modifiers: [modifier] }));
    this.price(true);
  }

  /** Removes a line's rate and its field. */
  removeRate(key: string): void {
    this.rateOffers.update((offers) => {
      const next = new Map(offers);
      next.delete(key);
      return next;
    });
    this.edit((ws) => setLine(ws, key, { suppliedRate: '', rateSystem: '' }));
  }

  /** Adds pasted or imported lines, with their upload marks, in place of empty lines (WS-05). */
  addRows(lines: readonly LineDraft[]): void {
    this.edit((ws) => ({
      ...ws,
      lines: [...ws.lines.filter((l) => !blankLine(l)), ...lines],
    }));
  }

  /**
   * Every line key in worksheet order, lines removed included, so a line brought back goes before the first line still
   * there that followed it, whatever was removed or brought back in between.
   */
  private sequence: string[] = [];

  /** Places keys new to the worksheet in the sequence: one added at the end goes last, one inserted after the line before it. */
  private follow(): void {
    const lines = this.worksheet().lines;
    let previous: string | null = null;
    lines.forEach(({ key }, i) => {
      if (!this.sequence.includes(key)) {
        const last = lines.slice(i + 1).every((l) => !this.sequence.includes(l.key));
        this.sequence.splice(
          last ? this.sequence.length : previous === null ? 0 : this.sequence.indexOf(previous) + 1,
          0,
          key,
        );
      }
      previous = key;
    });
  }

  /** Puts a removed line back between the lines it was between, in whatever order the notes are undone (WS-07). */
  bringBack(key: string): void {
    const removed = this.removedLines().find((r) => r.line.key === key);
    if (removed) {
      this.edit((ws) => {
        const lines = [...ws.lines];
        const keys = lines.map((l) => l.key);
        const at = this.sequence.indexOf(key);
        const next = at < 0 ? undefined : this.sequence.slice(at + 1).find((k) => keys.includes(k));
        const index =
          next !== undefined
            ? keys.indexOf(next)
            : at < 0
              ? Math.min(removed.index, lines.length)
              : lines.length;
        lines.splice(index, 0, removed.line);
        return { ...ws, lines };
      });
    }
  }

  /** Discards pending edits: the displayed estimate is current again, with no request, and no removal is offered back (WS-07). */
  restore(): void {
    const priced = this.priced();
    if (priced && !this.inFlight()) {
      this.edit(() => priced.worksheet);
      this.removedLines.set([]);
      this.sequence = priced.worksheet.lines.map((l) => l.key);
    }
  }

  /**
   * Opens a claim from a bulk job in place of the worksheet: a separate estimate, upload-marked, so it stays in page
   * memory and is never saved in the browser (BULK-01, WS-05).
   */
  openUpload(worksheet: Worksheet): void {
    this.cancel();
    this.reset(worksheet);
  }

  /**
   * Empties the worksheet and deletes the draft, keeping where services are given, which is the same for an office's next
   * claim; the lines, the deductible and the rest are the patient's, and national rates are chosen again. Undo brings back the
   * worksheet, its estimate and its history until a line is added; an empty worksheet is not cleared again, so a second press keeps what Undo brings back.
   */
  clear(): void {
    if (!this.clearable()) {
      return;
    }
    this.cancel();
    const before = {
      history: this.history(),
      priced: this.priced(),
      accepted: this.accepted(),
      changedAmounts: this.changedAmounts(),
      removedLines: this.removedLines(),
      sequence: this.sequence,
      national: this.national(),
    };
    this.reset(nextClaim(this.worksheet()));
    this.drafts.clear();
    this.undone.set(false);
    this.clearedFrom = before;
    this.cleared.set(true);
  }

  /** Whether Clear worksheet has anything to clear. */
  clearable(): boolean {
    return this.worksheet().lines.length > 0 || !!this.priced();
  }

  /** Brings back the worksheet as it was before Clear worksheet. */
  undoClear(): void {
    const before = this.clearedFrom;
    if (!before || this.inFlight()) {
      return;
    }
    this.reset(before.history.present);
    this.undone.set(true);
    this.history.set(before.history);
    this.priced.set(before.priced);
    this.accepted.set(before.accepted);
    this.changedAmounts.set(before.changedAmounts);
    this.removedLines.set(before.removedLines);
    this.sequence = before.sequence;
    this.national.set(before.national);
  }

  /**
   * Prices the whole worksheet; blocked only when it is empty or has malformed input (WS-07). With reveal, the estimate
   * that arrives is brought into view with focus on its heading; a cancel or a failure moves nothing.
   */
  price(reveal = false): boolean {
    const worksheet = this.worksheet();
    if (this.inFlight() || worksheet.lines.length === 0 || this.problems().length > 0) {
      return false;
    }
    this.revealNext = reveal;
    this.undone.set(false);
    const { body: entered, ids } = request(worksheet);
    const dates = referenceDates(this.accepted(), ids);
    const body = dates.length > 0 ? { ...entered, referenceDates: dates } : entered;
    const id = ++this.requests;
    this.inFlight.set(true);
    this.failure.set(null);
    this.serverProblems.set([]);
    const done = (outcome: Outcome | null, failure: string | null, named: FieldProblem[] = []) => {
      if (this.request?.id !== id) {
        return; // Canceled or superseded: never replaces the screen.
      }
      this.request = null;
      this.inFlight.set(false);
      if (outcome && this.revealNext) {
        this.revealPending.set(true);
      }
      if (this.afterLoad !== null) {
        this.repriced(this.afterLoad, !!outcome);
      }
      this.revealNext = false;
      if (outcome) {
        const before = this.priced();
        this.changedAmounts.set(
          before?.outcome.kind === 'priced' && outcome.kind === 'priced'
            ? repriced(
                {
                  worksheet: before.worksheet,
                  lines: before.outcome.result.lines,
                  ids: before.ids,
                },
                { worksheet, lines: outcome.result.lines, ids },
              )
            : new Set(),
        );
        this.priced.set({ worksheet, outcome, ids });
        this.removedLines.set([]);
        this.sequence = this.worksheet().lines.map((l) => l.key);
        this.restored.set(false);
      }
      this.failure.set(failure);
      this.serverProblems.set(named);
    };
    const subscription = this.api.price(body).subscribe({
      next: (result) => {
        done({ kind: 'priced', result }, null);
      },
      error: (error: unknown) => {
        const problem = error instanceof HttpErrorResponse ? (error.error as Problem | null) : null;
        if (error instanceof HttpErrorResponse && error.status === 422 && problem?.reason) {
          done({ kind: 'unpriced', result: problem as Schemas['UnpricedBody'] }, null);
        } else if (error instanceof HttpErrorResponse && error.status === 400 && problem?.errors) {
          done(null, 'Correct the fields marked in red.', named(problem.errors, ids));
        } else {
          done(null, failureText(error));
        }
      },
    });
    this.request = { id, subscription };
    return true;
  }

  /** Answers what the estimate could not know, so only the amount that applies stays, and prices again (RES-06). */
  decide(field: 'setting' | 'qpStatus', value: string): void {
    if (this.inFlight()) {
      return;
    }
    // A field that is wrong comes first: the question stays until its answer can be priced.
    if (this.problems().length > 0) {
      this.blocked.update((n) => n + 1);
      return;
    }
    this.edit((ws) => ({ ...ws, [field]: value }));
    this.price(true);
  }

  /** Accepts a whole reference-date offer and prices again with it (ENG-12). */
  acceptOffer(offer: Schemas['OfferBody']): void {
    const priced = this.priced();
    if (!priced || this.inFlight()) {
      return;
    }
    const keys = new Map([...priced.ids].map(([key, id]) => [id, key]));
    this.accepted.set(
      offer.sets.map((s) => ({ date: s.date, keys: s.lines.flatMap((id) => keys.get(id) ?? []) })),
    );
    this.price(true);
  }

  /** Stops requesting provisional estimates and prices again. */
  dropOffer(): void {
    if (!this.inFlight()) {
      this.accepted.set([]);
      this.price(true);
    }
  }

  /** The line key for a line ID in the last result. */
  keyOf(id: string): string | null {
    for (const [key, value] of this.priced()?.ids ?? []) {
      if (value === id) {
        return key;
      }
    }
    return null;
  }

  /** Forgets a reveal not yet shown, as when the person leaves the worksheet; a reply that comes later moves nothing. */
  dropReveal(): void {
    this.revealNext = false;
    this.revealPending.set(false);
  }

  /** Returns to editing at once; a late response is discarded. */
  cancel(): void {
    this.revealNext = false;
    if (this.afterLoad !== null && this.request) {
      this.repriced(this.afterLoad, false);
    }
    this.request?.subscription.unsubscribe();
    this.request = null;
    this.inFlight.set(false);
  }

  private reset(worksheet: Worksheet): void {
    this.dropReveal();
    this.undone.set(false);
    this.clearedFrom = null;
    this.cleared.set(false);
    this.history.set(start(worksheet));
    this.priced.set(null);
    this.accepted.set([]);
    this.national.set(false);
    this.changedAmounts.set(new Set());
    this.removedLines.set([]);
    this.sequence = worksheet.lines.map((l) => l.key);
    this.failure.set(null);
    this.serverProblems.set([]);
    this.restored.set(false);
  }

  // Asks which inputs each line needs whenever its code, modifiers, date or the setting change (WS-02). With a
  // setting, the line is asked about twice: without it, for the settings to choose from, which a chosen setting
  // hides, and in it, for what that setting's payment systems need, such as an ASC's area. Only whole modifiers count,
  // and the last answer stands until the next arrives, so the fields it shows do not come and go while someone types.
  // Answers are kept by what was asked until data is loaded on any page, so a line that comes back, by a note's Undo, the Edits Undo
  // or Redo, or a copy, shows whole at once rather than growing when the answer comes. A line already on the worksheet
  // asks again whenever its code, modifiers or date change.
  private readonly answered = new Map<string, LineNeeds>();
  /** Set when data was loaded: every line asks again. */
  private stale = false;

  private ask(lines: readonly LineDraft[], setting: string): void {
    const known = untracked(() => this.needs());
    const next = new Map<string, LineNeeds>();
    const stale = this.stale;
    this.stale = false;
    const sharing = new Set<string>();
    for (const line of lines) {
      const modifiers = line.modifiers.filter((m) => matches(inputShapes.modifier, m));
      const asked = [line.code, modifiers.join(' '), line.dateOfService, setting].join('|');
      const own = known.get(line.key);
      const had = own ?? this.answered.get(asked);
      if (had?.asked === asked && !stale) {
        next.set(line.key, had);
        continue;
      }
      if (!matches(inputShapes.code, line.code) || !wholeDate(line.dateOfService)) {
        if (had) {
          next.set(line.key, had);
        }
        continue;
      }
      next.set(line.key, {
        asked,
        inputs: typeof had?.inputs === 'object' ? had.inputs : 'loading',
      });
      // Lines asking the same thing at once, such as pasted rows, share one request, so their answers come together.
      if (sharing.has(asked)) {
        continue;
      }
      sharing.add(asked);
      const free = {
        id: '1',
        code: normalize(inputShapes.code, line.code),
        modifiers: modifiers.map((m) => normalize(inputShapes.modifier, m)),
        dateOfService: line.dateOfService,
      };
      this.api
        .requiredInputs({ lines: setting ? [free, { ...free, id: '2', setting }] : [free] })
        .subscribe({
          next: (response) => {
            const [any, chosen] = [response.lines.at(0), response.lines.at(1)];
            this.answer(asked, any === undefined ? 'failed' : inSetting(any, chosen));
          },
          error: () => {
            this.answer(asked, 'failed');
          },
        });
    }
    this.needs.set(next);
  }

  // Descriptions for codes typed into a line rather than chosen from search (DESC-01).
  private describe(lines: readonly LineDraft[]): void {
    const known = untracked(() => this.found());
    for (const line of lines) {
      const code = normalize(inputShapes.code, line.code);
      const key = described(code, line.dateOfService);
      if (!matches(inputShapes.code, code) || known.has(key)) {
        continue;
      }
      const none = { code, description: null, shortDescription: null, matched: '' };
      // Until the answer for this date comes, another date's stands, so the line does not lose its words for a moment.
      const before = [...known.values()].reverse().find((i) => i.code === code);
      const keep = (item: Schemas['SearchItem']): void => {
        untracked(() => {
          this.found.update((f) => new Map(f).set(key, item));
        });
      };
      keep(before ?? none);
      // As a code only: a line's code may come from a file, so it is never sent to an AI model (WS-05).
      this.api.searchCodes(code, dateFor(line.dateOfService), true).subscribe({
        next: (r) => {
          keep(r.items.find((i) => i.code === code) ?? none);
        },
        error: () => {
          keep(none);
        },
      });
    }
  }

  /** Gives an answer to every line still asking it; a line edited since asks something else and keeps its own. */
  private answer(asked: string, inputs: LineNeeds['inputs']): void {
    if (typeof inputs === 'object') {
      this.answered.delete(asked);
      this.answered.set(asked, { asked, inputs });
      if (this.answered.size > 500) {
        this.answered.delete(this.answered.keys().next().value ?? '');
      }
    }
    this.needs.update((needs) => {
      const asking = [...needs].filter(([, n]) => n.asked === asked).map(([key]) => key);
      if (asking.length === 0) {
        return needs; // Superseded by later edits.
      }
      const next = new Map(needs);
      for (const key of asking) {
        next.set(key, { asked, inputs });
      }
      return next;
    });
  }
}

/** Whether two worksheets hold the same values. */
/** The date a code is looked up on: the one given, or today while none is typed in full. */
function dateFor(date: string | null | undefined): string {
  return date && wholeDate(date) ? date : today();
}

/** The key of a code's descriptions on a date. */
function described(code: string, date: string | null | undefined): string {
  return `${code} ${dateFor(date)}`;
}

function same(a: Worksheet, b: Worksheet): boolean {
  return a === b || JSON.stringify(a) === JSON.stringify(b);
}

/** Server field errors, mapped from request line IDs back to line keys. */
function named(errors: readonly FieldError[], ids: ReadonlyMap<string, string>): FieldProblem[] {
  const keys = new Map([...ids].map(([key, id]) => [id, key]));
  return errors.map((e) => {
    const match = /^lines\[(\d+)\]\.(.+)$/.exec(e.field);
    // The setting, the facility's area and the hospital are entered once for the worksheet.
    const worksheetField = match
      ? ({ setting: 'setting', 'location.cbsa': 'cbsa', 'location.ccn': 'ccn' } as const)[
          match[2] as 'setting' | 'location.cbsa' | 'location.ccn'
        ]
      : undefined;
    if (worksheetField) {
      return { line: null, field: worksheetField, message: e.message };
    }
    if (match) {
      const field =
        match[2] === 'location.zip'
          ? 'zip'
          : match[2].startsWith('suppliedRate')
            ? 'suppliedRate'
            : match[2];
      return {
        line: keys.get(String(Number(match[1]) + 1)) ?? null,
        field,
        message: e.message,
      } as FieldProblem;
    }
    const year = /^settings\.deductible\.(\d{4})\b/.exec(e.field)?.[1];
    const field = year ? `remaining-${year}` : e.field.replace(/^settings\./, '');
    return { line: null, field, message: e.message } as FieldProblem;
  });
}

function failureText(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    if (error.status === 0) {
      return 'Breaking B could not be reached. Check your connection and try again.';
    }
    if (error.status === 429) {
      return 'Too many requests. Wait a moment and try again.';
    }
    const detail = (error.error as Problem | null)?.detail;
    if (typeof detail === 'string') {
      return detail;
    }
  }
  return 'The estimate could not be calculated. Try again.';
}
