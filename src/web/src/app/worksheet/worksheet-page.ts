import { NgTemplateOutlet } from '@angular/common';
import {
  Component,
  computed,
  afterNextRender,
  DestroyRef,
  effect,
  inject,
  Injector,
  linkedSignal,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { Api, type Schemas } from '../api/api';
import { Patience } from '../api/patience';
import {
  DescriptionPreference,
  descriptionSource,
  type DescriptionType,
} from '../core/descriptions';
import { AccountService } from '../core/account';
import { Rules } from '../core/rules';
import { inputShapes } from '../core/input-shapes';
import { Results } from '../results/results';
import { ClampedText } from '../shared/clamped-text';
import { KeepsHeight } from '../shared/keeps-height';
import { Explain } from '../shared/explain';
import { rentalMonth, type RentalMonth } from '../shared/rental-month';
import { sourceText } from '../shared/source-text';
import { dollars, paymentSystems, systemName } from '../results/view';
import { Status } from '../shared/status';
import { Typed } from '../shared/typed';
import { PhraseLookup } from '../lookup/phrase-lookup';
import { typing } from '../shell/shortcuts';
import { afterPress } from '../shared/after-press';
import { bringIntoView, pageMoved, visibleBottom } from '../shared/bring-into-view';
import { focusLater } from '../shared/focus-later';
import { narrowWindow } from '../shared/narrow-window';
import { CodeSearch } from './code-search';
import {
  modifierWords,
  modifiersToAdd,
  otherModifiers,
  recommendedModifiers,
} from './modifier-choices';
import { ModifierPicker } from './modifier-picker';
import { denialsOf, type LineRate, LineRates, type Rates } from './line-rates';
import { PasteRows } from './paste-rows';
import { PlaceSearch } from './place-search';
import { PricePanel, todoText } from './price-panel';
import {
  blankLine,
  type ClinicianField,
  clinicianFields,
  criticalAccess,
  type Deductible,
  type DeductibleStatus,
  duplicateLine,
  type FieldProblem,
  hasArea,
  type LineDraft,
  type LineField,
  matches,
  nextLine,
  normalize,
  removeLine,
  setCode,
  setLine,
  setPlace,
  today,
  wholeDate,
  type WorksheetField,
  years,
} from './model';
import { andList, fieldNames } from './edit-words';
import { WorksheetStore } from './worksheet-store';

/** Fields a line shows only when its code needs them (WS-02). */
const conditional = ['charge', 'rentalMonth', 'patients'] as const;
type Conditional = (typeof conditional)[number];

const addZip = 'Add a ZIP code';

/** The fields of a claim, as the panel names what to enter or correct. */
const remedied: Readonly<Partial<Record<string, string>>> = {
  cbsa: 'the county',
  ccn: 'the hospital',
  charge: 'the charge',
  code: 'the procedure code',
  dateOfService: 'the date of service',
  mipsPercent: 'the MIPS adjustment',
  modifiers: 'the modifiers',
  patients: 'the number of patients',
  rentalMonth: 'the rental month',
  suppliedRate: 'your rate',
  units: 'the units',
  zip: 'the ZIP code',
};

const labels: Record<Conditional, string> = {
  charge: 'Charge',
  rentalMonth: 'Rental month',
  patients: 'Patients on the trip',
};

/** How much of a copy shows below the window's edge after Duplicate, in pixels. */
const copyShown = 80;
/** How much of a copy showing already counts as a sign of it, in pixels. */
const copyHint = 24;
/** How long the note over Duplicate says where the copy is, in milliseconds. */
const copiedShown = 4000;

/** What to say for a line that came, given its number, and when it was asked for. */
interface News {
  readonly text: (n: string) => string;
  readonly at: number;
}

/** Where a pointer pressed, or null for a key: a click from a key has no detail. */
function pointerAt(event: Event | undefined): { x: number; y: number } | null {
  return event instanceof MouseEvent && event.detail > 0
    ? { x: event.clientX, y: event.clientY }
    : null;
}

/** How soon a ZIP code whose lookup failed is looked up again, in milliseconds. */
const lookAgainAfter = 6000;

/** How long a ZIP code lookup takes before the page says that it waits: a quick answer must not flash other words first. */
const slowAfter = 400;

type Located =
  | { readonly kind: 'none' }
  | { readonly kind: 'checking' }
  | { readonly kind: 'done'; readonly location: Schemas['LocationResponse'] }
  | { readonly kind: 'failed' };

/** What a line shows besides its fields, and the code it is for. */
interface LineView {
  readonly code: string;
  /** Everything it asked for is there. */
  readonly whole: boolean;
  readonly inputs: Schemas['LineInputs'] | null;
  readonly rate: LineRate | undefined;
  /** What it needs before it has a rate. */
  readonly wants: string;
  /** Its date is outside every date its code can be priced for. */
  readonly outside: boolean;
  /** It has no modifiers. */
  readonly bare: boolean;
}

/** A line's last rate while the next is typed or asked for: dimmed, as its caption says. */
function standing(last: LineRate | undefined, now: LineRate | undefined): LineRate | undefined {
  const before = last?.kind === 'rates' ? last : last?.kind === 'loading' ? last.before : null;
  if (before) {
    return { kind: 'loading', before, asking: now?.kind === 'loading' && now.asking };
  }
  return last?.kind === 'none' && last.denied && now?.kind === 'none' ? now : last;
}

/** Whether a key press belongs to an open dialog, which has keys of its own. */
function inDialog(event: KeyboardEvent): boolean {
  return event.target instanceof Element && !!event.target.closest('dialog[open]');
}

/** The pricing worksheet (WS-01..07): search and lines, settings, Price, and the estimate. */
@Component({
  selector: 'app-worksheet-page',
  imports: [
    ClampedText,
    CodeSearch,
    Explain,
    KeepsHeight,
    ModifierPicker,
    NgTemplateOutlet,
    PasteRows,
    PhraseLookup,
    PlaceSearch,
    PricePanel,
    Results,
    Status,
    Typed,
  ],
  templateUrl: './worksheet-page.html',
  styleUrls: ['./worksheet-page.scss', './claim-lines.scss'],
  host: {
    // Set with the first values, so the frame before them, without the parts that depend on one, is not shown, nor a
    // restored claim before its lines are whole (DSN-04).
    '[class.drawn]': '!store.opening()',
    '(document:click)': 'closeWhy($event.target)',
    '(document:keydown)': 'key($event)',
    '(focusout)': 'fieldLeft()',
  },
})
export class WorksheetPage {
  private readonly api = inject(Api);
  protected readonly patience = inject(Patience);
  protected readonly store = inject(WorksheetStore);
  protected readonly rates = inject(LineRates);
  protected readonly denialsOf = denialsOf;
  protected readonly dollars = dollars;
  /** Why Price did nothing, beside its button, until the person changes something. */
  protected readonly notice = signal('');
  protected readonly preference = inject(DescriptionPreference);
  protected readonly account = inject(AccountService);
  private readonly search = viewChild(CodeSearch);
  /** Find the code with AI, once chosen: its dialog is loaded only then (AI-04). */
  protected readonly lookupStart = signal<{
    readonly phrase: string;
    readonly date: string;
    readonly items: readonly Schemas['SearchItem'][];
  } | null>(null);
  protected readonly rules = inject(Rules);
  protected readonly sourceText = sourceText;
  protected readonly descriptionSource = descriptionSource;

  protected readonly shapes = inputShapes;
  /** Today, for a line whose date of service is empty. */
  protected readonly today = today();
  /** Display options are open. */
  protected readonly display = signal(false);
  /** The panel lies along the bottom, where only the price and its button fit (WS-09). */
  protected readonly narrow = narrowWindow();
  protected readonly conditional = conditional;
  protected readonly systemName = systemName;
  protected readonly systems = paymentSystems;
  protected readonly worksheet = this.store.worksheet;
  /** Lines that are not blank: a paste replaces the blank ones. */
  protected readonly filledLines = computed(
    () => this.worksheet().lines.filter((l) => !blankLine(l)).length,
  );
  protected readonly locked = this.store.inFlight;
  /** Fields whose check is shown: after leaving the field, or after Price. */
  private readonly touched = signal<ReadonlySet<string>>(new Set());
  /**
   * Fields being typed in that showed no error when typing began: a new error waits until the field is left or Price
   * is chosen, while one already shown is checked again as the person types (DSN-09).
   */
  private readonly quiet = signal<ReadonlySet<string>>(new Set());
  private readonly attempted = signal(false);
  /** A paste or drop refused for length, by field ID (DSN-09). */
  protected readonly refused = signal<ReadonlyMap<string, string>>(new Map());
  protected readonly open = signal<ReadonlySet<string>>(new Set());
  /** Where the description each AI explanation used came from, by code and date (AI-14, EXP-09). */
  private readonly explanations = signal<ReadonlyMap<string, Schemas['SourceBody']>>(new Map());
  protected readonly located = signal<Located>({ kind: 'none' });
  protected readonly unlisted = computed(() => {
    const at = this.located();
    return at.kind === 'done' && at.location.status === 'notFound';
  });
  /**
   * Where the ZIP code is of: equipment is priced where the patient lives, an ambulance where it picks the patient up,
   * all else where it is given.
   */
  protected readonly zipHint = computed(() => {
    const lines = this.worksheet().lines.map((l) => this.inputs(l.key)?.paymentSystems ?? []);
    const only = (system: string) =>
      lines.length > 0 && lines.every((s) => s.length > 0 && s.every((x) => x === system));
    return only('dmepos')
      ? 'Where the patient lives.'
      : only('ambulance')
        ? 'Where the patient is picked up.'
        : 'Where the service is given.';
  });
  private readonly paste = viewChild.required(PasteRows);
  /** Conditional fields that just appeared, and lines just removed, for screen readers (WS-06). */
  protected readonly appeared = signal('');
  /** The line search just added, shown under the search field while it keeps focus (SRCH-01). */
  protected readonly searchAdded = signal('');
  private shownFields: ReadonlySet<string> | null = null;

  /**
   * The years whose deductible is asked: the lines' own, or this year's before there are any, since nearly every Part B
   * service uses it and a field that waits for the first line moves the page.
   */
  protected readonly years = computed(() => {
    const own = years(this.worksheet());
    return own.length > 0 ? own : [this.today.slice(0, 4)];
  });
  /** A year answered that no line falls in: its answer is for that year only, so another year's box starts unanswered. */
  protected readonly otherYear = computed(
    () =>
      Object.entries(this.worksheet().deductible).find(
        ([year, d]) => d.status !== 'unknown' && !this.years().includes(year),
      )?.[0] ?? null,
  );
  /** The numbers of the lines whose code depends on who provided it (WS-03). */
  private readonly clinicianLines = computed(() =>
    this.worksheet().lines.flatMap((line, i) => {
      const inputs = this.store.needs().get(line.key)?.inputs;
      return typeof inputs === 'object' &&
        inputs.optional.some((n) => (clinicianFields as readonly string[]).includes(n.input))
        ? [i + 1]
        : [];
    }),
  );
  private readonly lineKeys = computed(() =>
    this.worksheet()
      .lines.map((l) => l.key)
      .join(),
  );
  private readonly answered = signal<{ lines: string; fields: readonly ClinicianField[] } | null>(
    null,
  );
  /** Settings changed here since the claim's lines last changed: they stay, so none goes from under the person changing it (DSN-09). */
  private readonly keptFields = computed(() => {
    const answered = this.answered();
    return answered?.lines === this.lineKeys() ? answered.fields : [];
  });
  /** Whether any line's code depends on who provided it, or a setting is already set or was just changed. */
  protected readonly asksClinician = computed(
    () =>
      this.clinicianLines().length > 0 ||
      this.keptFields().length > 0 ||
      clinicianFields.some((f) => this.worksheet()[f] !== ''),
  );
  /** That the card is the claim's, not the line's above it, and which lines it matters to. */
  protected readonly clinicianNote = computed(() => {
    const [lines, all] = [this.clinicianLines(), this.worksheet().lines.length];
    if (lines.length === 0) {
      return 'No line on this claim depends on these answers now.';
    }
    const which =
      lines.length === all && all > 1
        ? 'every line'
        : `${lines.length === 1 ? 'line' : 'lines'} ${new Intl.ListFormat('en-US').format(lines.map(String))}`;
    return `One set of answers for the whole claim. They can change the rate of ${which}${lines.length < all ? ', not of the others' : ''}.`;
  });
  /** Whether a setting is set, or any line's payment system reads it: anesthesia ignores the practitioner (ADJ-01). */
  protected asks(field: ClinicianField): boolean {
    return (
      this.worksheet()[field] !== '' ||
      this.keptFields().includes(field) ||
      [...this.store.needs().values()].some(
        (n) => typeof n.inputs === 'object' && n.inputs.optional.some((i) => i.input === field),
      )
    );
  }

  /** Whether any line's code has a different conversion factor for qualifying APM participants (ADJ-10). */
  protected readonly asksQualifying = computed(
    () =>
      this.worksheet().qpStatus !== '' ||
      this.keptFields().includes('qpStatus') ||
      [...this.store.needs().values()].some(
        (n) =>
          typeof n.inputs === 'object' && n.inputs.optional.some((i) => i.input === 'qpStatus'),
      ),
  );
  /** The whole claim's answer, which a line has until it gets its own (ADJ-10). */
  protected readonly claimQualifying = computed(() => {
    const status = this.worksheet().qpStatus;
    return status === 'qp' ? 'Yes' : status === 'notQp' ? 'No' : 'not known';
  });

  /** What the place of service does for the claim as it stands (WS-03, PS-04). */
  protected readonly settingHint = computed(() => {
    const [setting, choices] = [this.worksheet().setting, this.settingChoices()];
    if (setting === 'asc' || setting === 'outpatientHospital') {
      return "The facility is paid an amount of its own, shown apart from the clinician's.";
    }
    if (setting === criticalAccess) {
      return 'For a hospital that bills Medicare for its clinicians (Method II). If they bill for themselves, choose Facility.';
    }
    return choices.length > 0 && setting === ''
      ? 'It changes the rate: until you choose, both are shown.'
      : 'It changes the rate of some services.';
  });
  /** The settings the lines' payment systems offer; asc only where CMS's ASC lists have a code. */
  protected readonly settingChoices = computed(() => [
    ...new Set(
      [...this.store.needs().values()].flatMap((n) =>
        typeof n.inputs === 'object'
          ? n.inputs.optional.filter((i) => i.input === 'setting').flatMap((i) => i.choices)
          : [],
      ),
    ),
  ]);
  /**
   * Whether the facility's area is asked for: the ASC setting is chosen (PS-ASC), or a hospital outpatient
   * department, where it stands in for an unknown CCN (PS-06).
   */
  protected readonly asksCbsa = computed(() => hasArea(this.worksheet().setting));
  /** Whether the hospital is asked for: the hospital outpatient department setting is chosen (PS-06). */
  protected readonly asksCcn = computed(() => this.worksheet().setting === 'outpatientHospital');
  /** A hospital's CCN is entered whole, so the area that stands in for it is not asked. */
  protected readonly hospitalKnown = computed(
    () =>
      this.asksCcn() &&
      this.store.unknownPlace() !== 'ccn' &&
      matches(inputShapes.ccn, normalize(inputShapes.ccn, this.worksheet().ccn)),
  );
  protected readonly needsCbsa = computed(() =>
    [...this.store.needs().values()].some(
      (n) => typeof n.inputs === 'object' && n.inputs.required.some((i) => i.input === 'cbsa'),
    ),
  );
  private readonly shown = computed(() => {
    const all = [...this.store.problems(), ...this.store.serverProblems()];
    const attempted = this.attempted();
    const touched = this.touched();
    const quiet = this.quiet();
    return all.filter(
      (p) =>
        this.store.serverProblems().includes(p) ||
        ((attempted || touched.has(this.id(p.field, p.line))) &&
          !quiet.has(this.id(p.field, p.line))),
    );
  });

  constructor() {
    this.rates.shown.set(true);
    inject(DestroyRef).onDestroy(() => {
      this.rates.shown.set(false);
    });
    // What Price could not do is said until something changes.
    effect(() => {
      this.worksheet();
      untracked(() => {
        this.notice.set('');
      });
    });
    // What a refreshed page brings back unfinished says so at once: it holds back every rate, and nobody is typing it now.
    effect(() => {
      if (this.store.restored()) {
        untracked(() => {
          const ids = this.store
            .problems()
            .filter((p) => p.line === null)
            .map((p) => this.id(p.field, null));
          this.touched.update((t) => new Set([...t, ...ids]));
        });
      }
    });
    // Files a press waited for are in: the button works again, so what it could not do is no longer so.
    effect(() => {
      const waits = this.rates.waitsFor();
      untracked(() => {
        if (this.waited && waits === '') {
          this.waited = false;
          this.notice.set('');
        }
      });
    });
    // An estimate that arrives after the person left the worksheet is not brought into view when they come back.
    inject(DestroyRef).onDestroy(() => {
      this.store.dropReveal();
      this.store.undone.set(false);
    });
    // Announce conditional fields as they appear, not those already there when the page opens (WS-06).
    effect(() => {
      const lines = this.worksheet().lines;
      const needs = this.store.needs();
      this.newsDue();
      const shown = new Map<string, { key: string; name: string }>();
      lines.forEach((line) => {
        for (const field of this.fields(line)) {
          shown.set(`${line.key}|${field}`, { key: line.key, name: labels[field] });
        }
      });
      untracked(() => {
        const before = this.shownFields;
        this.shownFields = new Set(shown.keys());
        const added = [...shown]
          .filter(([key]) => before && !before.has(key))
          .map(([, field]) => field);
        // A line restored, copied or added says so, with the fields it has, once its inputs are known or a second has
        // passed; fields that appear on other lines are named by line.
        const waiting = new Map<string, News>();
        const news = new Map<string, News>();
        const now = Date.now();
        for (const [key, item] of this.news) {
          const line = lines.find((l) => l.key === key);
          const known = needs.get(key)?.inputs;
          if (
            line &&
            now - item.at < 1000 &&
            (known === 'loading' ||
              (known === undefined &&
                matches(inputShapes.code, line.code) &&
                /^\d{4}-\d{2}-\d{2}$/.test(line.dateOfService)))
          ) {
            waiting.set(key, item);
          } else if (line) {
            news.set(key, item);
          }
        }
        this.news = waiting;
        if (waiting.size > 0) {
          setTimeout(() => {
            this.newsDue.update((n) => n + 1);
          }, 1000);
        }
        const number = (key: string) => String(lines.findIndex((l) => l.key === key) + 1);
        const said: string[] = [];
        for (const [key, item] of news) {
          const names = added.filter((f) => f.key === key).map((f) => f.name);
          said.push(
            `${item.text(number(key))}.${names.length > 0 ? ` It has ${fieldNames(names)}.` : ''}`,
          );
        }
        const others = new Map<string, string[]>();
        for (const f of added) {
          if (!news.has(f.key) && !waiting.has(f.key)) {
            others.set(f.key, [...(others.get(f.key) ?? []), f.name]);
          }
        }
        // Lines that gained the same fields are named together.
        const alike = new Map<string, { names: string[]; lines: string[] }>();
        for (const [key, names] of others) {
          const group = alike.get(names.join('|')) ?? { names, lines: [] };
          group.lines.push(number(key));
          alike.set(names.join('|'), group);
        }
        for (const { names, lines: numbers } of alike.values()) {
          said.push(
            numbers.length === 1
              ? `Line ${numbers[0] ?? ''} now has ${fieldNames(names)}.`
              : `Lines ${andList(numbers)} now each have ${fieldNames(names)}.`,
          );
        }
        if (said.length > 0) {
          this.say(said.join(' '));
        }
      });
    });
    // Where the worksheet's ZIP code is, as pricing reads it (GEO-04). Looked up again only when the ZIP code or the date
    // changes, so other edits leave its live region quiet (WS-06).
    // A lookup that failed is tried again every few seconds, and at once when a field is left or an estimate arrives; what it
    // said stays until the answer comes, so typing moves nothing and the live region stays quiet.
    effect(() => {
      this.left();
      this.store.priced();
      untracked(() => {
        if (this.located().kind === 'failed') {
          this.lookAgain.update((n) => n + 1);
        }
      });
    });
    // An answer that could not be priced for a wrong field, and fields the server refused, are shown as Price claim shows
    // them: the first one in view, with focus.
    effect(() => {
      if (this.store.blocked() > 0) {
        untracked(() => {
          this.price();
        });
      }
    });
    effect(() => {
      if (this.store.serverProblems().length > 0) {
        setTimeout(() => {
          bringIntoView(
            document.querySelector<HTMLElement>('app-worksheet-page [aria-invalid="true"]'),
          );
        });
      }
    });
    // A ZIP code whose file was still loading is looked up again as files come in (ENG-14).
    effect(() => {
      this.rates.tried();
      untracked(() => {
        const at = this.located();
        if (at.kind === 'done' && at.location.reason?.reason === 'still_loading') {
          this.lookAgain.update((n) => n + 1);
        }
      });
    });
    const where = computed(
      () => ({
        zip: this.worksheet().zip.trim(),
        date: this.store.searchDate(),
        again: this.lookAgain(),
      }),
      { equal: (a, b) => a.zip === b.zip && a.date === b.date && a.again === b.again },
    );
    effect((cleanup) => {
      const { zip, date } = where();
      if (!matches(inputShapes.zip, zip)) {
        this.located.set({ kind: 'none' });
        return;
      }
      let slow: ReturnType<typeof setTimeout> | undefined;
      untracked(() => {
        const at = this.located();
        const again =
          (at.kind === 'failed' ||
            (at.kind === 'done' && at.location.reason?.reason === 'still_loading')) &&
          this.lookedUp === `${zip}|${date}`;
        if (!again) {
          // Until the wait is worth a word, the hint stays, or the same ZIP code's answer when only the date changed.
          if (!this.lookedUp.startsWith(`${zip}|`)) {
            this.located.set({ kind: 'none' });
          }
          slow = setTimeout(() => {
            this.located.set({ kind: 'checking' });
          }, slowAfter);
        }
        this.lookedUp = `${zip}|${date}`;
      });
      let next: ReturnType<typeof setTimeout> | undefined;
      const subscription = this.api.resolveLocation(zip, date).subscribe({
        next: (location) => {
          clearTimeout(slow);
          this.located.set({ kind: 'done', location });
        },
        error: () => {
          clearTimeout(slow);
          this.located.set({ kind: 'failed' });
          next = setTimeout(() => {
            this.lookAgain.update((n) => n + 1);
          }, lookAgainAfter);
        },
      });
      cleanup(() => {
        clearTimeout(slow);
        clearTimeout(next);
        subscription.unsubscribe();
      });
    });
  }

  /** Clears the worksheet; focus goes to the Undo under the button. */
  protected clear(event: Event): void {
    if (this.locked() || !this.store.clearable() || this.justPressed(event)) {
      return; // Nothing to clear, or a second press: focus stays on the button.
    }
    this.store.clear();
    this.pressed(event);
    this.afterRender(() => {
      this.moveTo(document.getElementById('undo-clear'));
    });
  }

  /** Brings the worksheet back. Ctrl+Z, a key of its own, comes with no event and is never taken for a second press. */
  protected undoClear(event?: Event): void {
    if (event && this.justPressed(event)) {
      return;
    }
    this.store.undoClear();
    this.pressed(event);
    this.afterRender(() => {
      this.moveTo(document.getElementById('clear-worksheet'));
    });
  }

  /**
   * The button that last acted, where the pointer pressed it, the element it moved focus to, and when. Within half a
   * second a second press on the same button, such as a double click, is not taken for another, nor is a key pressed
   * again or a pointer pressed again at the same spot on what focus moved to. A press anywhere else acts (DSN-09).
   */
  private last: {
    from: EventTarget | null;
    to: Element | null;
    at: number;
    point: { x: number; y: number } | null;
  } = { from: null, to: null, at: 0, point: null };

  private pressed(event: Event | undefined): void {
    this.last = {
      from: event?.currentTarget ?? null,
      to: null,
      at: Date.now(),
      point: pointerAt(event),
    };
    pageMoved();
  }

  private justPressed(event: Event, hold = 500): boolean {
    const on = event.currentTarget;
    if (on === null || Date.now() - this.last.at >= hold) {
      return false;
    }
    if (on === this.last.from) {
      return true;
    }
    if (on !== this.last.to) {
      return false;
    }
    const point = pointerAt(event);
    const before = this.last.point;
    return (
      point === null ||
      (before !== null && Math.hypot(point.x - before.x, point.y - before.y) <= 10)
    );
  }

  /** Moves focus after an action, bringing it into view only when it is out of view. */
  private moveTo(target: HTMLElement | null): void {
    if (!target) {
      return;
    }
    this.last.to = target;
    target.focus({ preventScroll: true });
    const box = target.getBoundingClientRect();
    if (box.top < 0 || box.bottom > visibleBottom()) {
      bringIntoView(target);
    }
  }

  // Adding and changing lines.

  protected addBlank(event: Event): void {
    // Focus can have come here from a button just pressed, whose second press adds nothing.
    if (this.justPressed(event)) {
      return;
    }
    const line = nextLine(this.worksheet());
    this.store.edit((ws) => ({ ...ws, lines: [...ws.lines, line] }));
    setTimeout(() => document.getElementById(this.id('code', line.key))?.focus());
  }

  protected setCode(key: string, value: string): void {
    this.typing('code', key);
    this.store.edit((ws) => setCode(ws, key, value.trim().toUpperCase()));
  }

  protected set(key: string, field: LineField, value: string): void {
    this.typing(field, key);
    const change: Partial<LineDraft> =
      field === 'modifiers'
        ? {
            modifiers: value
              .split(/[\s,]+/)
              .filter((m) => m !== '')
              .map((m) => m.toUpperCase()),
          }
        : { [field]: value };
    this.store.edit((ws) => setLine(ws, key, change));
  }

  protected setWorksheet(
    field: 'zip' | 'setting' | 'cbsa' | 'ccn' | 'ascQuality',
    value: string,
  ): void {
    this.typing(field, null);
    this.store.edit((ws) => (field === 'zip' ? setPlace(ws, value) : { ...ws, [field]: value }));
  }

  protected setRate(key: string, value: string): void {
    this.typing('suppliedRate', key);
    this.store.setRate(key, value);
  }

  /** The button goes with the field, so the line's code takes the keyboard. */
  protected removeRate(key: string): void {
    this.store.removeRate(key);
    focusLater(this.id('code', key));
  }

  protected setClinician(field: ClinicianField, value: string): void {
    this.answered.set({ lines: this.lineKeys(), fields: [...this.keptFields(), field] });
    this.typing(field, null);
    this.store.edit((ws) => ({ ...ws, [field]: value }));
  }

  protected setDeductible(year: string, change: Partial<Deductible>): void {
    if (change.remaining !== undefined) {
      this.typing(`remaining-${year}`, null);
    }
    this.store.edit((ws) => {
      const before = ws.deductible[year] ?? { status: 'unknown', remaining: '' };
      return { ...ws, deductible: { ...ws.deductible, [year]: { ...before, ...change } } };
    });
  }

  /** The field a year's amount left to pay is checked and refused as. */
  protected leftField(year: string): `remaining-${string}` {
    return `remaining-${year}`;
  }

  protected deductible(year: string): Deductible {
    return this.worksheet().deductible[year] ?? { status: 'unknown', remaining: '' };
  }

  protected deductibleStatus(value: string): DeductibleStatus {
    return value as DeductibleStatus;
  }

  /**
   * Removes a line, said in the note under the lines. Focus goes to the Remove of the line that takes its place, else the
   * one before it, else Add a line, scrolling only if it is out of view.
   */
  protected remove(key: string, event: Event): void {
    if (this.locked() || this.justPressed(event)) {
      return;
    }
    const lines = this.worksheet().lines;
    const at = lines.findIndex((l) => l.key === key);
    const line = at < 0 ? undefined : lines[at];
    this.store.edit((ws) => removeLine(ws, key));
    this.pressed(event);
    const left = lines.length - 1;
    this.say(
      `Line ${String(at + 1)} removed${line ? `: ${this.summary(line)}` : ''}. ` +
        `${left === 0 ? 'No lines' : left === 1 ? '1 line' : `${String(left)} lines`} left.`,
    );
    this.afterRender(() => {
      const now = this.worksheet().lines;
      const next = now.at(Math.min(at, now.length - 1));
      this.moveTo(document.getElementById(next ? 'remove-' + next.key : 'add-line'));
    });
  }

  /** A line as announcements name it: its code, modifiers, date of service and units. */
  protected summary(line: LineDraft): string {
    const units = line.units.trim();
    return [
      [line.code.trim() || 'no code', ...line.modifiers].join(' '),
      line.dateOfService,
      units ? `${units} ${units === '1' ? 'unit' : 'units'}` : '',
    ]
      .filter((part) => part !== '')
      .join(', ');
  }

  private readonly injector = inject(Injector);

  /** Runs once the page shows the change just made, so positions and elements are current. */
  private afterRender(run: () => void): void {
    afterNextRender(run, { injector: this.injector });
  }

  /** Says something for screen readers, heard again even when it repeats (WS-06). */
  private say(text: string): void {
    this.appeared.set('');
    setTimeout(() => {
      this.appeared.set(text);
    });
  }

  /** What to say for a line copied or added, by key, once its fields are known; given its number. */
  private news = new Map<string, News>();
  /** Raised a second after news is held, so it is said even while the server is slow. */
  private readonly newsDue = signal(0);
  /** Raised when a field is left. */
  private readonly left = signal(0);
  /** The ZIP code and date last looked up. */
  private lookedUp = '';

  private addNews(key: string, text: (n: string) => string): void {
    this.news.set(key, { text, at: Date.now() });
  }

  /** Raised to look the ZIP code up again after a failed lookup. */
  private readonly lookAgain = signal(0);

  /** Adds a code chosen in search, said with its line; the search field stays in view to add another (SRCH-01). */
  protected addFound(item: Schemas['SearchItem']): void {
    this.adding(item.code, () => {
      this.store.addFromSearch(item);
    });
  }

  /** A code the lookup found, added as one chosen in search is; one search listed keeps its description (AI-04). */
  protected addLookedUp(code: string): void {
    const item = this.lookupStart()?.items.find((i) => i.code === code);
    if (item) {
      this.addFound(item);
    } else {
      this.adding(code, () => {
        this.store.addCode(code);
      });
    }
    this.search()?.clear();
  }

  private adding(code: string, add: () => void): void {
    const before = new Map(this.worksheet().lines.map((l) => [l.key, l.code.trim()]));
    add();
    const line = this.worksheet().lines.find(
      (l) => l.code === code && (before.get(l.key) ?? '') === '',
    );
    if (line) {
      this.addNews(line.key, (n) => `Line ${n} added: ${this.summary(line)}`);
      this.searchAdded.set(
        `Line ${String(this.worksheet().lines.indexOf(line) + 1)} added: ${[line.code, ...line.modifiers].join(' ')}`,
      );
    } else {
      this.searchAdded.set(this.locked() ? 'Nothing added while pricing' : '');
      if (this.locked()) {
        this.say('Nothing added while pricing.');
      }
    }
    this.afterRender(() => {
      const search = document.getElementById('code-search');
      const box = search?.getBoundingClientRect();
      if (box && (box.top < 0 || box.bottom > visibleBottom())) {
        search?.scrollIntoView({ block: 'nearest' });
      }
    });
  }

  /** The line last duplicated and its copy, for a moment. */
  private readonly copied = signal<{ from: string; copy: string } | null>(null);
  private copiedTimer: ReturnType<typeof setTimeout> | undefined;

  /** The number of a line's copy just made, while it is there: the copy itself may be below the window. */
  protected copyOf(key: string): number {
    const copied = this.copied();
    return copied?.from === key
      ? this.worksheet().lines.findIndex((l) => l.key === copied.copy) + 1
      : 0;
  }

  protected duplicate(key: string, event: Event): void {
    if (this.locked() || this.justPressed(event)) {
      return;
    }
    const lines = this.worksheet().lines;
    const before = new Set(lines.map((l) => l.key));
    const from = lines.findIndex((l) => l.key === key) + 1;
    this.store.edit((ws) => duplicateLine(ws, key));
    this.pressed(event);
    const copy = this.worksheet().lines.find((l) => !before.has(l.key));
    if (copy) {
      this.addNews(copy.key, (n) => `Line ${n} added, a copy of line ${String(from)}`);
      clearTimeout(this.copiedTimer);
      this.copied.set({ from: key, copy: copy.key });
      this.copiedTimer = setTimeout(() => {
        this.copied.set(null);
      }, copiedShown);
      const button = event.currentTarget instanceof HTMLElement ? event.currentTarget : null;
      // From a key, when none of the copy shows, its start comes into view below the button, which stays in view. A
      // pointer press moves nothing under the pointer: the note over the button says where the copy is.
      const byKey = !(event instanceof MouseEvent) || event.detail === 0;
      this.afterRender(() => {
        const start = document.getElementById(this.id('code', copy.key))?.closest('.line');
        if (
          byKey &&
          button &&
          start &&
          start.getBoundingClientRect().top > visibleBottom() - copyHint
        ) {
          const by = Math.min(
            start.getBoundingClientRect().top + copyShown - visibleBottom(),
            button.getBoundingClientRect().top - 8,
          );
          if (by > 0) {
            window.scrollBy(0, by);
            pageMoved();
          }
        }
      });
    }
  }

  /** A paste or drop into the code field is checked whole: too long, and the field keeps its value (DSN-09). */
  protected insert(event: ClipboardEvent | DragEvent, key: string): void {
    const text =
      'clipboardData' in event
        ? event.clipboardData?.getData('text')
        : event.dataTransfer?.getData('text');
    if (text === undefined || this.locked()) {
      return;
    }
    event.preventDefault();
    const input = event.target as HTMLInputElement;
    const pasted = 'clipboardData' in event;
    const start = pasted ? (input.selectionStart ?? input.value.length) : input.value.length;
    const end = pasted ? (input.selectionEnd ?? start) : start;
    const next = (input.value.slice(0, start) + text.trim() + input.value.slice(end)).trim();
    const id = this.id('code', key);
    if (next.length > inputShapes.code.maxLength) {
      this.refused.update((r) => new Map(r).set(id, inputShapes.code.tooLong));
      return;
    }
    this.refused.update((r) => {
      const map = new Map(r);
      map.delete(id);
      return map;
    });
    this.setCode(key, next);
  }

  // Display.

  protected id(field: string, line: string | null): string {
    return line ? `${field}-${line}` : `worksheet-${field}`;
  }

  protected fieldLeft(): void {
    this.left.update((n) => n + 1);
  }

  protected leave(field: string, line: string | null): void {
    const id = this.id(field, line);
    afterPress(() => {
      this.touched.update((t) => new Set(t).add(id));
      this.quiet.update((q) => {
        const next = new Set(q);
        next.delete(id);
        return next;
      });
    });
  }

  /** A field typed in without an error showing stays quiet until it is left (DSN-09). */
  private typing(field: string, line: string | null): void {
    const id = this.id(field, line);
    const showing =
      this.refused().has(id) || this.shown().some((p) => p.field === field && p.line === line);
    if (!showing && !this.quiet().has(id)) {
      this.quiet.update((q) => new Set(q).add(id));
    }
  }

  protected problem(field: FieldProblem['field'], line: string | null): string | null {
    const refused = this.refused().get(this.id(field, line));
    return (
      refused ?? this.shown().find((p) => p.field === field && p.line === line)?.message ?? null
    );
  }

  /** Whether a field of the line already says this, as after Price claim refuses it. */
  protected said(line: string, text: string): boolean {
    return this.shown().some((p) => p.line === line && p.message === text);
  }

  protected describedBy(
    field: FieldProblem['field'],
    line: string | null,
    ...more: string[]
  ): string | null {
    const ids = [...more];
    if (this.problem(field, line)) {
      ids.push(`${this.id(field, line)}-error`);
    }
    return ids.length > 0 ? ids.join(' ') : null;
  }

  protected changed(key: string, field: LineField): boolean {
    return this.store.markers().changed.get(key)?.has(field) ?? false;
  }

  protected changedWorksheet(field: WorksheetField): boolean {
    return this.store.markers().worksheet.has(field);
  }

  protected added(key: string): boolean {
    return this.store.markers().added.has(key);
  }

  protected position(key: string): number {
    return this.worksheet().lines.findIndex((l) => l.key === key) + 1;
  }

  protected inputs(key: string): Schemas['LineInputs'] | null {
    return this.views().get(key)?.inputs ?? null;
  }

  /**
   * What each line shows besides its fields. While something on it is typed or asked for, it stays as it last was whole, the
   * rate dimmed, and then changes once: its parts come from several answers, and one at a time they would move the page
   * with each letter (DSN-09).
   */
  protected readonly views = linkedSignal<
    ReadonlyMap<string, LineView>,
    ReadonlyMap<string, LineView>
  >({
    source: () => {
      const pending = this.rates.pending();
      const rates = this.rates.rates();
      const needs = this.store.needs();
      return new Map(
        this.worksheet().lines.map((line) => {
          const need = needs.get(line.key);
          const inputs = typeof need?.inputs === 'object' ? need.inputs : null;
          // Until the line's fields are known, one may decide its rate, so the rate is dimmed.
          const rate = rates.get(line.key);
          return [
            line.key,
            {
              code: line.code.trim().toUpperCase(),
              whole: !pending.has(line.key) && !need?.settling,
              inputs,
              rate:
                need?.inputs === 'loading' && rate?.kind === 'rates'
                  ? { kind: 'loading', before: rate, asking: true }
                  : rate,
              wants: this.lacks(line, inputs),
              outside: this.outsideDates(line, inputs),
              bare: line.modifiers.length === 0,
            },
          ];
        }),
      );
    },
    computation: (now, before) =>
      new Map(
        [...now].map(([key, line]) => {
          const last = before?.value.get(key);
          return [
            key,
            line.whole || !last?.whole || last.code !== line.code
              ? line
              : { ...last, rate: standing(last.rate, line.rate) },
          ];
        }),
      ),
  });

  /** What pricing assumes when units are left empty: 1 until the code's inputs say otherwise (ENG-06). */
  protected unitsDefault(key: string): string {
    return this.inputs(key) ? (this.need(key, 'units')?.default ?? '') : '1';
  }

  protected need(key: string, input: string): Schemas['InputBody'] | null {
    const inputs = this.inputs(key);
    return inputs
      ? ([...inputs.required, ...inputs.optional].find((i) => i.input === input) ?? null)
      : null;
  }

  /** The modifiers with rates of their own for a line's code: those to recommend, and the rest (MOD-02). */
  protected modifiers(key: string): { readonly recommended: string[]; readonly others: string[] } {
    const choices = this.need(key, 'modifiers')?.choices ?? [];
    return { recommended: recommendedModifiers(choices), others: otherModifiers(choices) };
  }

  protected unknownPlace(field: 'cbsa' | 'ccn', value: string | null): void {
    this.store.unknownPlaces.update((u) => ({ ...u, [field]: value ?? undefined }));
  }

  /** What a line still needs before Medicare's rate can show, as what to do; empty when nothing is missing. */
  private lacks(line: LineDraft, inputs: Schemas['LineInputs'] | null): string {
    if (this.store.unknownPlace() !== null) {
      return this.store.unknownPlace() === 'ccn' ? 'Choose the hospital' : 'Choose the county';
    }
    const required = inputs?.required ?? [];
    const input = required.find((i) => {
      switch (i.input) {
        case 'modifiers':
          return i.choices.length > 0
            ? modifiersToAdd(i.choices, line.modifiers).length > 0
            : line.modifiers.length === 0;
        case 'zip':
          return !line.zip && !this.worksheet().zip.trim();
        case 'ccn':
          // Its county stands in for a hospital that is not listed, and so does the area of a ZIP code.
          return (
            this.worksheet().ccn.trim() === '' &&
            this.worksheet().cbsa.trim() === '' &&
            this.worksheet().zip.trim() === ''
          );
        case 'cbsa':
          // The area of a ZIP code stands in; where it has none or two, the answer about the rate says so.
          return (
            this.worksheet().cbsa.trim() === '' &&
            this.worksheet().zip.trim() === '' &&
            line.zip.trim() === ''
          );
        case 'rentalMonth':
        case 'patients':
          return line[i.input].trim() === '';
        default:
          return false;
      }
    });
    switch (input?.input) {
      case 'modifiers':
        return input.choices.length > 0
          ? `Add modifier ${modifierWords(modifiersToAdd(input.choices, line.modifiers))}`
          : 'Add a modifier';
      case 'zip':
        return addZip;
      case 'ccn':
        return 'Choose the hospital';
      case 'cbsa':
        return 'Choose the county';
      case 'rentalMonth':
        return 'Enter the rental month';
      case 'patients':
        return 'Enter the number of patients';
      default:
        return this.store.wantsZip() && line.code.trim() !== '' && line.zip.trim() === ''
          ? addZip
          : '';
    }
  }

  /** Moves to the search box, as the text under it says. */
  protected toSearch(): void {
    const box = document.querySelector<HTMLInputElement>('app-code-search input');
    box?.focus();
    box?.scrollIntoView({ block: 'nearest' });
  }

  /** The rates a line shows: its own, or while a change is being priced, those before it. */
  protected shownRates(rate: LineRate | undefined): Rates | null {
    return rate?.kind === 'rates' ? rate : rate?.kind === 'loading' ? rate.before : null;
  }

  /** What a line's rate is for, while an answer can shorten it: until then its room stays, so nothing moves (RES-06). */
  protected keepsRate(line: LineDraft): string | null {
    const shown = this.shownRates(this.views().get(line.key)?.rate);
    return this.store.decided().size > 0 || (!!shown && this.ranged(shown))
      ? [line.code, ...line.modifiers, line.dateOfService, line.units].join()
      : null;
  }

  /**
   * Whether the place or the clinician decides a line's rate: its rates then have a column of their own, as wide for one as
   * for two, so an answer does not wrap the description beside them anew (RES-06).
   */
  protected decides(line: LineDraft): boolean {
    const shown = this.shownRates(this.views().get(line.key)?.rate);
    return (
      (!!shown && (shown.rates.length > 1 || this.ranged(shown))) ||
      (this.store.decided().size > 0 &&
        (!!this.need(line.key, 'setting') || !!this.need(line.key, 'qpStatus')))
    );
  }

  /** Whether a line's rates have six digits, which take more rows on the smallest phones. */
  protected long(line: LineDraft): boolean {
    const shown = this.shownRates(this.views().get(line.key)?.rate);
    return !!shown?.rates.some((r) => Number(r.to ?? r.value) >= 100_000);
  }

  /**
   * What a line needs before its rate can show. Once a field that is wrong is left, that is what to correct, not what the
   * line lacked before it was typed in.
   */
  protected wanted(line: LineDraft): string {
    const view = this.views().get(line.key);
    const stands = !view?.wants && !!this.shownRates(view?.rate);
    return !stands &&
      line.code.trim() !== '' &&
      this.rates.pending().has(line.key) &&
      this.shown().some((p) => p.line === line.key)
      ? 'Correct what is marked below to see the rate'
      : view?.wants
        ? `${view.wants} to see the rate`
        : '';
  }

  /**
   * What stands between the claim and its estimate, in the order it is on the page: what to enter, correct or choose. A
   * field being typed in counts only where nothing can be priced without it.
   */
  protected readonly todo = computed((): readonly string[] => {
    const lines = this.worksheet().lines;
    if (lines.length === 0) {
      return [];
    }
    const say = (key: string | null, what: string) =>
      key === null
        ? `${what}.`
        : `Line ${String(this.position(key))}: ${what.charAt(0).toLowerCase()}${what.slice(1)}.`;
    const quiet = this.quiet();
    const wrong = this.store.problems().flatMap((p) => {
      const typed = quiet.has(this.id(p.field, p.line));
      return typed && !['code', 'dateOfService', 'zip'].includes(p.field)
        ? []
        : [{ line: p.line, what: this.remedy(p, typed) }];
    });
    const told = new Set(wrong.map((w) => w.line));
    const lacking = lines.flatMap((l) => {
      const what = this.views().get(l.key)?.wants ?? '';
      return what === '' || told.has(l.key) || (what === addZip && this.store.wantsZip())
        ? []
        : // The hospital and its county are chosen once for the claim.
          [{ line: what.startsWith('Choose') ? null : l.key, what }];
    });
    // What the claim needs comes first, then each line's in turn.
    const all = [...wrong, ...lacking];
    const inOrder = [null, ...lines.map((l) => l.key)].flatMap((key) =>
      all.filter((x) => x.line === key),
    );
    return [...new Set(inOrder.map((x) => say(x.line, x.what)))];
  });

  /** "Enter the ZIP code", "Correct the units": what to do about a problem; the field itself says what is wrong with it. */
  private remedy(problem: FieldProblem, typed: boolean): string {
    if (problem.field === 'cbsa' || problem.field === 'ccn') {
      return `Choose ${remedied[problem.field] ?? ''}`;
    }
    if (problem.message.startsWith('Choose')) {
      return problem.message.replace(/\.$/, '');
    }
    const line = this.worksheet().lines.find((l) => l.key === problem.line);
    const empty =
      problem.field === 'zip'
        ? (line ?? this.worksheet()).zip.trim() === ''
        : problem.field === 'code'
          ? line?.code.trim() === ''
          : problem.field === 'dateOfService' && line?.dateOfService === '';
    const year = /^remaining-(.+)$/.exec(problem.field)?.[1];
    const name = year
      ? `the deductible left for ${year}`
      : (remedied[problem.field] ?? 'what is marked');
    return `${typed || empty ? 'Enter' : 'Correct'} ${name}`;
  }

  /** Whether a rate shown is a range, for want of what decides it. */
  protected ranged(shown: Rates): boolean {
    return shown.rates.some((r) => r.to);
  }

  /** " for 3 units", after the rate's name, when the line has more than one; anesthesia's are minutes. */
  protected forUnits(line: LineDraft): string {
    const units = line.units.trim();
    const minutes = this.inputs(line.key)?.paymentSystems.includes('anesthesia');
    return units === '' || units === '1' ? '' : ` for ${units} ${minutes ? 'minutes' : 'units'}`;
  }

  /** Whether a line's date is outside every date its code can be priced for. */
  private outsideDates(line: LineDraft, inputs: Schemas['LineInputs'] | null): boolean {
    const dates = inputs?.availablePricingDates ?? [];
    const day = line.dateOfService;
    return dates.length > 0 && wholeDate(day) && !dates.some((d) => d.from <= day && day <= d.to);
  }

  /** Whether a line shows its rate field: a result offered it, or the line holds a rate (ENG-13). */
  protected showsRate(line: LineDraft): boolean {
    return (
      this.store.rateOffers().has(line.key) || line.suppliedRate !== '' || line.rateSystem !== ''
    );
  }

  /** The conditional fields a line shows: those its code needs, and any that already hold a value. */
  protected fields(line: LineDraft): Conditional[] {
    return conditional.filter((f) => this.need(line.key, f) || line[f].trim() !== '');
  }

  /** How to ask for a line's rental month (WS-02). */
  protected rental(line: LineDraft): RentalMonth {
    return rentalMonth(line.rentalMonth, line.modifiers, this.need(line.key, 'rentalMonth')?.rule);
  }

  protected nameOf(field: Conditional): string {
    return labels[field];
  }

  /** Those shown under the line: the charge has its place beside the units. */
  protected below(line: LineDraft): Conditional[] {
    return this.fields(line).filter((f) => f !== 'charge');
  }

  protected item(line: LineDraft): Schemas['SearchItem'] | null {
    const item = this.store.item(line.code, line.dateOfService);
    return item && (item.descriptions?.length || item.description) ? item : null;
  }

  protected explained(line: LineDraft, code: string, source: Schemas['SourceBody']): void {
    this.explanations.update((m) => new Map(m).set(`${code} ${line.dateOfService}`, source));
  }

  protected explainedFrom(line: LineDraft, code: string): Schemas['SourceBody'] | undefined {
    return this.explanations().get(`${code} ${line.dateOfService}`);
  }

  protected toggle(id: string): void {
    if (id.startsWith('why-')) {
      this.rules.load();
    }
    this.open.update((o) => {
      // One reason at a time: it lies over the lines.
      const other = (i: string): boolean =>
        i !== id && i.startsWith('why-') && id.startsWith('why-');
      const next = new Set([...o].filter((i) => !other(i)));
      if (!next.delete(id)) {
        next.add(id);
      }
      return next;
    });
  }

  /** A press or the keyboard anywhere but in a field's reason, or on its button, closes it; so does Escape (DSN-09). */
  protected closeWhy(at: EventTarget | null): void {
    if (at instanceof Element && at.closest('.why, .why-text')) {
      return;
    }
    if ([...this.open()].some((id) => id.startsWith('why-'))) {
      this.open.update((o) => new Set([...o].filter((id) => !id.startsWith('why-'))));
    }
  }

  protected isOpen(id: string): boolean {
    return this.open().has(id);
  }

  protected choose(type: string): void {
    this.preference.choose(type as DescriptionType);
  }

  protected ranges(ranges: readonly Schemas['DateRangeBody'][]): string {
    return ranges.map((r) => (r.from === r.to ? r.from : `${r.from} to ${r.to}`)).join(', ');
  }

  // Pricing.

  /** Whether the notice shown says which files Price waits for. */
  private waited = false;

  protected price(): void {
    if (this.locked()) {
      return;
    }
    if (this.worksheet().lines.length === 0) {
      this.notice.set(
        'There is nothing to price yet. Add a code in the search box, then choose Price claim.',
      );
      bringIntoView(document.getElementById('code-search'));
      return;
    }
    if (this.rates.waitsFor() !== '') {
      this.notice.set(this.rates.waitsFor());
      this.waited = true;
      return;
    }
    this.attempted.set(true);
    this.quiet.set(new Set());
    if (this.store.problems().length > 0) {
      this.notice.set(todoText(this.todo()));
      // The errors show at once; focus goes to the first, after they render.
      setTimeout(() => {
        bringIntoView(
          document.querySelector<HTMLElement>('app-worksheet-page [aria-invalid="true"]'),
        );
      });
      return;
    }
    this.store.price(true);
  }

  /** Returns to editing; focus stays with Price, which Cancel stood beside. */
  protected cancel(): void {
    this.store.cancel();
    setTimeout(() => document.getElementById('price')?.focus());
  }

  protected key(event: KeyboardEvent): void {
    if (event.key === 'Tab') {
      setTimeout(() => {
        this.closeWhy(document.activeElement);
      });
    } else if (event.key === 'Escape') {
      // From a link in the reason, the keyboard goes back to the button that opened it.
      const id = document.activeElement?.closest('.why-text')?.id;
      this.closeWhy(null);
      if (id) {
        document.querySelector<HTMLElement>(`[aria-controls="${id}"]`)?.focus();
      }
    }
    if (
      this.store.cleared() &&
      // Autofill sends key events without a key.
      (event.key as string | undefined)?.toLowerCase() === 'z' &&
      (event.ctrlKey || event.metaKey) &&
      !event.shiftKey &&
      !typing(event) &&
      !inDialog(event)
    ) {
      // Ctrl+Z right after Clear worksheet is its Undo; in a field or an open dialog it stays the browser's undo.
      event.preventDefault();
      this.undoClear();
    } else if (event.key === 'Enter' && (event.ctrlKey || event.metaKey) && !inDialog(event)) {
      event.preventDefault();
      this.price();
    } else if (
      event.key === '/' &&
      !typing(event) &&
      !event.ctrlKey &&
      !event.metaKey &&
      !event.altKey
    ) {
      event.preventDefault();
      this.search()?.focus();
    }
  }

  /** Find the code with AI, chosen in search: a box with the phrase, editable, and what is sent (AI-04). */
  protected lookUp(phrase: string, items: readonly Schemas['SearchItem'][]): void {
    // A date from an upload is never sent to web search, so the lookup then asks for today (BULK-08).
    const date = this.store.searchDateMarked() ? today() : this.store.searchDate();
    this.lookupStart.set({ phrase, date, items });
  }
}
