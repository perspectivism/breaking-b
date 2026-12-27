import { HttpErrorResponse } from '@angular/common/http';
import { DOCUMENT, Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import {
  catchError,
  map,
  type Observable,
  retry,
  share,
  type Subscription,
  throwError,
  timer,
} from 'rxjs';
import { Api, type Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { inputShapes } from '../core/input-shapes';
import { Loads, loadFailure, loadOutcome, loadReason } from '../core/loads';
import { Drafts } from './drafts';
import { distinctModifiers, modifiersToAdd } from './modifier-choices';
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
  /** What the load alone came to, once the text says what became of the estimate too. */
  readonly loaded?: string;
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
  /** Asked for again: these are the ones from before, until the answer comes. */
  readonly settling?: boolean;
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
 * The worksheet (WS-01..07): edits as whole values, the last priced inputs and their estimate,
 * one request at a time, and the tab's draft. Lives as long as the page.
 */
@Injectable({ providedIn: 'root' })
export class WorksheetStore {
  private readonly api = inject(Api);
  private readonly loads = inject(Loads);
  private readonly account = inject(AccountService);
  private readonly drafts = inject(Drafts);

  private readonly sheet = signal<Worksheet>(emptyWorksheet);
  /** Reference dates accepted from an offer (ENG-12), sent with each price until the user stops them. */
  private readonly accepted = signal<readonly Accepted[]>([]);
  /** The questions answered beside the estimate, which stay there so an answer can be changed (RES-06). */
  readonly decided = signal<ReadonlySet<'setting' | 'qpStatus'>>(new Set());
  private request: { id: number; subscription: Subscription } | null = null;
  private requests = 0;
  private restoredFor: string | null = null;

  readonly worksheet = this.sheet.asReadonly();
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
  /** Whether what is being priced is an answer chosen beside the estimate: only the amounts change, once it arrives (RES-06). */
  private readonly answering = signal(false);
  /** Whether an answer is being priced now, which its question says. */
  readonly pricingAnswer = computed(() => this.inFlight() && this.answering());
  /** Why the last answer could not be priced, said with its question; the answer before it is marked again. */
  readonly answerFailure = signal<string | null>(null);
  /** The answers the amounts on screen are for, while another is priced. */
  private before:
    | (Pick<Worksheet, 'setting' | 'qpStatus'> & {
        readonly decided: ReadonlySet<'setting' | 'qpStatus'>;
      })
    | null = null;
  /** Why the last request failed; the draft is kept. */
  readonly failure = signal<string | null>(null);
  /** Errors the server named, by line key (or null) and field. */
  readonly serverProblems = signal<readonly FieldProblem[]>([]);
  /** Moves on when an answer could not be priced because a field is wrong, so the page shows which. */
  readonly blocked = signal(0);
  readonly restored = signal(false);
  /** A restored claim's lines still wait for their descriptions and fields, for a moment at most: shown before, each would grow (DSN-04). */
  readonly opening = signal(false);
  /** An estimate a Price asked to show has arrived: the results bring it into view and take it (WS-07). */
  readonly revealPending = signal(false);
  private revealNext = false;
  /** Whether the worksheet was just cleared, so Undo can bring it back. */
  readonly cleared = signal(false);
  /** Whether Undo just brought the worksheet back, said in its place until the next edit, price, clear or leaving the page. */
  readonly undone = signal(false);
  private clearedFrom: {
    worksheet: Worksheet;
    priced: Priced | null;
    accepted: readonly Accepted[];
    changedAmounts: ReadonlySet<string>;
    decided: ReadonlySet<'setting' | 'qpStatus'>;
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

  readonly markers = computed(() => {
    const priced = this.priced()?.worksheet ?? null;
    // An answer being priced is no change to ask about: a note that comes and goes would only move the page.
    return markers(this.answering() && priced ? priced : this.worksheet(), priced);
  });
  /** Whether a press on an answer has to wait: another answer does not, and takes the place of the one being priced. */
  readonly holdsAnswers = computed(() => this.inFlight() && !this.answering());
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
  /** What stands where the estimate will be, also before the code that shows one has loaded. */
  readonly unpriced = computed(
    () =>
      `${this.worksheet().lines.length > 0 ? 'Choose' : 'Add a line, then choose'} Price claim to see what Medicare pays, what the patient pays and the math.`,
  );
  /** Price claim before the first result, Reprice claim after (WS-07). */
  readonly action = computed(() => (this.priced() ? 'Reprice claim' : 'Price claim'));
  readonly current = computed(() => !!this.priced() && !this.markers().pending);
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
          if (draft) {
            this.opening.set(true);
            setTimeout(() => {
              this.opening.set(false);
            }, openWithin);
          }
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
    // After both lookups above, so a claim that asks nothing opens at once.
    effect(() => {
      this.worksheet();
      if (this.opening()) {
        this.opened();
      }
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

  /** Makes an edit. Ignored while a request is in flight: inputs are locked. An edit that changes nothing is none. */
  edit(change: (worksheet: Worksheet) => Worksheet): void {
    if (this.inFlight()) {
      return;
    }
    const before = this.worksheet();
    const after = change(before);
    if (same(after, before)) {
      return;
    }
    this.sheet.set(after);
    this.restored.set(false);
    this.answerFailure.set(null);
    this.serverProblems.set([]);
    this.undone.set(false);
    // A ZIP code or setting typed after New claim keeps its Undo; a line added ends it.
    if (after.lines.length > 0) {
      this.clearedFrom = null;
      this.cleared.set(false);
    } else {
      // An estimate is of the lines it priced: with the last one removed it is of nothing, and a new line starts afresh.
      this.priced.set(null);
      this.accepted.set([]);
      this.changedAmounts.set(new Set());
      // Nor does what was said of it stay: why it failed, or that it was repriced.
      this.failure.set(null);
      this.dataLoad.update((d) => (d?.loaded ? { ...d, text: d.loaded } : d));
    }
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
          loaded,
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
    this.edit((ws) => setLine(ws, key, { suppliedRate: amount, rateSystem: system }));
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

  /**
   * The modifiers a line lacks, each way it could be priced (RES-04): one modifier, or several entered together. None that
   * would make more than a line may have.
   */
  modifierFixes(key: string | null): readonly (readonly string[])[] {
    const line = this.worksheet().lines.find((l) => l.key === key);
    const inputs = key ? this.needs().get(key)?.inputs : undefined;
    if (!line || typeof inputs !== 'object') {
      return [];
    }
    const choices = inputs.required.find((i) => i.input === 'modifiers')?.choices ?? [];
    return modifiersToAdd(choices, line.modifiers).filter(
      (way) => line.modifiers.length + way.length <= inputShapes.modifier.most,
    );
  }

  /** Adds the modifiers a result asked for and prices again, in one step. */
  addModifiers(key: string, modifiers: readonly string[]): void {
    this.edit((ws) =>
      setLine(ws, key, {
        modifiers: [...(ws.lines.find((l) => l.key === key)?.modifiers ?? []), ...modifiers],
      }),
    );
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
   * worksheet and its estimate until a line is added; a second press keeps what Undo brings back.
   */
  clear(): void {
    if (!this.clearable()) {
      return;
    }
    this.cancel();
    const before = {
      worksheet: this.worksheet(),
      priced: this.priced(),
      accepted: this.accepted(),
      decided: this.decided(),
      changedAmounts: this.changedAmounts(),
      national: this.national(),
    };
    this.reset(nextClaim(this.worksheet()));
    this.drafts.clear();
    this.undone.set(false);
    // A claim cleared before is still what Undo brings back when only settings were typed since.
    if (before.worksheet.lines.length > 0 || before.priced || !this.clearedFrom) {
      this.clearedFrom = before;
    }
    this.cleared.set(true);
  }

  /** Whether New claim has anything to clear: a line, an estimate, or a setting that belongs to the last patient. */
  clearable(): boolean {
    const now = this.worksheet();
    return now.lines.length > 0 || !!this.priced() || this.national() || !same(now, nextClaim(now));
  }

  /** Brings back the worksheet as it was before Clear worksheet. */
  undoClear(): void {
    const before = this.clearedFrom;
    if (!before || this.inFlight()) {
      return;
    }
    this.reset(before.worksheet);
    this.undone.set(true);
    this.priced.set(before.priced);
    this.accepted.set(before.accepted);
    this.decided.set(before.decided);
    this.changedAmounts.set(before.changedAmounts);
    this.national.set(before.national);
  }

  /**
   * Prices the whole worksheet; blocked only when it is empty or has malformed input (WS-07). With reveal, the estimate
   * that arrives is brought into view with focus on its heading; a cancel or a failure moves nothing.
   */
  price(reveal = false): boolean {
    // A modifier counts once: one written twice, also where the person is still in the field, is dropped first.
    this.edit((ws) => ({
      ...ws,
      lines: ws.lines.map((l) => {
        const once = distinctModifiers(l.modifiers);
        return once.length < l.modifiers.length ? { ...l, modifiers: once } : l;
      }),
    }));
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
    this.answerFailure.set(null);
    this.serverProblems.set([]);
    const done = (outcome: Outcome | null, failure: string | null, named: FieldProblem[] = []) => {
      if (this.request?.id !== id) {
        return; // Canceled or superseded: never replaces the screen.
      }
      this.request = null;
      this.inFlight.set(false);
      const answered = this.answering();
      this.answering.set(false);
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
          // An answer is chosen for the amounts it changes, so none is marked as changed.
          !answered && before?.outcome.kind === 'priced' && outcome.kind === 'priced'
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
        this.restored.set(false);
        this.before = null;
      }
      if (answered && failure !== null) {
        // The amounts are for the answer before, so that is the one marked.
        this.takeBack();
        this.answerFailure.set(`Your answer was not priced, so nothing changed. ${failure}`);
      }
      this.failure.set(answered ? null : failure);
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

  /**
   * Answers what the estimate could not know, so only the amount that applies stays, or with nothing asks for them all
   * again, and prices (RES-06). The buttons stay where they are, so nothing is brought into view.
   */
  decide(field: 'setting' | 'qpStatus', value: string): void {
    if (this.holdsAnswers() || this.worksheet()[field] === value) {
      return;
    }
    // A field that is wrong comes first: the question stays until its answer can be priced.
    if (this.problems().length > 0) {
      this.blocked.update((n) => n + 1);
      return;
    }
    const { setting, qpStatus } = this.worksheet();
    const before = this.before ?? { setting, qpStatus, decided: this.decided() };
    this.before = null;
    this.cancel();
    this.decided.update((d) => new Set([...d, field]));
    this.edit((ws) => ({ ...ws, [field]: value }));
    this.answering.set(this.price());
    this.before = this.answering() ? before : null;
  }

  /** Marks the answers the amounts on screen are for again, after one that was not priced. */
  private takeBack(): void {
    const before = this.before;
    this.before = null;
    if (before) {
      const { decided, ...answers } = before;
      this.edit((ws) => ({ ...ws, ...answers }));
      this.decided.set(decided);
    }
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
    this.answering.set(false);
    this.takeBack();
  }

  private reset(worksheet: Worksheet): void {
    this.dropReveal();
    this.undone.set(false);
    this.clearedFrom = null;
    this.cleared.set(false);
    this.sheet.set(worksheet);
    this.priced.set(null);
    this.accepted.set([]);
    this.decided.set(new Set());
    this.national.set(false);
    this.changedAmounts.set(new Set());
    this.failure.set(null);
    this.answerFailure.set(null);
    this.before = null;
    this.serverProblems.set([]);
    this.restored.set(false);
  }

  // Asks which inputs each line needs whenever its code, modifiers, date or the setting change (WS-02). With a
  // setting, the line is asked about twice: without it, for the settings to choose from, which a chosen setting
  // hides, and in it, for what that setting's payment systems need, such as an ASC's area. Only whole modifiers count,
  // and the last answer stands until the next arrives, so the fields it shows do not come and go while someone types.
  // Answers are kept by what was asked until data is loaded on any page, so a line that comes back, by New claim's Undo
  // or a copy, shows whole at once rather than growing when the answer comes. A line already on the worksheet
  // asks again whenever its code, modifiers or date change.
  private readonly answered = new Map<string, LineNeeds>();
  /** Set when data was loaded: every line asks again. */
  private stale = false;
  /** Lookups under way, by what they ask; one no line asks any more ends, however long Breaking B takes to be ready. */
  private readonly asking = new Map<string, Subscription>();
  private readonly describing = new Map<string, Subscription>();

  private ask(lines: readonly LineDraft[], setting: string): void {
    const known = untracked(() => this.needs());
    const next = new Map<string, LineNeeds>();
    const stale = this.stale;
    this.stale = false;
    if (stale) {
      ended(this.asking, new Set());
    }
    const questions = new Map<string, readonly Schemas['LineBody'][]>();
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
        settling: true,
      });
      // Lines asking the same thing, such as pasted rows, share one answer.
      if (this.asking.has(asked) || questions.has(asked)) {
        continue;
      }
      const free = {
        id: '1',
        code: normalize(inputShapes.code, line.code),
        modifiers: modifiers.map((m) => normalize(inputShapes.modifier, m)),
        dateOfService: line.dateOfService,
      };
      questions.set(asked, setting ? [free, { ...free, setting }] : [free]);
    }
    this.needs.set(next);
    for (const [asked, inputs] of this.inputsOf(questions)) {
      // Asked again until it is answered, as the line's rate is: without its fields a line cannot be completed. One
      // Breaking B refuses is not.
      const answered = inputs.pipe(
        retry({
          delay: (error: unknown) =>
            error instanceof HttpErrorResponse && error.status === 400
              ? throwError(() => error)
              : timer(askAgain),
        }),
      );
      this.asking.set(
        asked,
        answered.subscribe({
          next: (found) => {
            this.asking.delete(asked);
            this.answer(asked, found);
            this.opened();
          },
          error: () => {
            this.asking.delete(asked);
            this.answer(asked, 'failed');
            this.opened();
          },
        }),
      );
    }
    ended(this.asking, new Set([...next.values()].map((n) => n.asked)));
  }

  // Asks for many lines at once, so that a pasted claim does not use up the requests a person has in a minute (API-03). A
  // request ends once no line wants any of its answers. One with a line that cannot be read answers none of them, so each
  // is then asked for alone.
  private inputsOf(
    questions: ReadonlyMap<string, readonly Schemas['LineBody'][]>,
  ): Map<string, Observable<LineNeeds['inputs']>> {
    const found = new Map<string, Observable<LineNeeds['inputs']>>();
    const all = [...questions];
    for (let start = 0; start < all.length; start += questionsAtOnce) {
      const together = all.slice(start, start + questionsAtOnce);
      const lines = together
        .flatMap(([, asks]) => asks)
        .map((line, i) => ({ ...line, id: String(i + 1) }));
      const response = this.api.requiredInputs({ lines }).pipe(share());
      let first = 0;
      for (const [asked, asks] of together) {
        const at = first;
        first += asks.length;
        found.set(
          asked,
          response.pipe(
            map(({ lines: answers }) => {
              const any = answers.at(at);
              return any === undefined
                ? 'failed'
                : inSetting(any, asks.length > 1 ? answers.at(at + 1) : undefined);
            }),
            catchError((error: unknown) =>
              together.length > 1 && error instanceof HttpErrorResponse && error.status === 400
                ? (this.inputsOf(new Map([[asked, asks]])).get(asked) ?? throwError(() => error))
                : throwError(() => error),
            ),
          ),
        );
      }
    }
    return found;
  }

  // Descriptions for codes typed into a line rather than chosen from search (DESC-01).
  private describe(lines: readonly LineDraft[]): void {
    const wanted = new Set(
      lines.map((l) => described(normalize(inputShapes.code, l.code), l.dateOfService)),
    );
    // Not known yet, so a line that asks for it later asks again.
    const dropped = ended(this.describing, wanted);
    const known = untracked(() => {
      if (dropped.length > 0) {
        this.found.update((f) => new Map([...f].filter(([key]) => !dropped.includes(key))));
      }
      return this.found();
    });
    const sent = new Set<string>();
    for (const line of lines) {
      const code = normalize(inputShapes.code, line.code);
      const key = described(code, line.dateOfService);
      if (!matches(inputShapes.code, code) || known.has(key) || sent.has(key)) {
        continue;
      }
      sent.add(key);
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
      this.describing.set(
        key,
        this.api.searchCodes(code, dateFor(line.dateOfService), true).subscribe({
          next: (r) => {
            this.describing.delete(key);
            keep(r.items.find((i) => i.code === code) ?? none);
            this.opened();
          },
          error: () => {
            this.describing.delete(key);
            keep(none);
            this.opened();
          },
        }),
      );
    }
  }

  /** Shows a restored claim once no line waits for an answer. */
  private opened(): void {
    if (this.asking.size === 0 && this.describing.size === 0) {
      this.opening.set(false);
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

/** How many lines are asked about in one request, which takes 50: each is asked about twice when a setting is chosen (WS-02). */
const questionsAtOnce = 25;

/** How long, in milliseconds, until what a line needs is asked for again after a failure. */
const askAgain = 6000;

/** The longest a restored claim waits for its lines to be whole, in milliseconds. */
const openWithin = 1000;

/** Ends the lookups that nothing wants any more, and says which. */
function ended(lookups: Map<string, Subscription>, wanted: ReadonlySet<string>): string[] {
  const keys = [...lookups.keys()].filter((key) => !wanted.has(key));
  for (const key of keys) {
    lookups.get(key)?.unsubscribe();
    lookups.delete(key);
  }
  return keys;
}

/** The date a code is looked up on: the one given, or today while none is typed in full. */
function dateFor(date: string | null | undefined): string {
  return date && wholeDate(date) ? date : today();
}

/** The key of a code's descriptions on a date. */
function described(code: string, date: string | null | undefined): string {
  return `${code} ${dateFor(date)}`;
}

/** Whether two worksheets hold the same values. */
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
