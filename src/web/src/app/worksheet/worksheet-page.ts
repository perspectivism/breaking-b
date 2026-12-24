import { NgTemplateOutlet } from '@angular/common';
import {
  Component,
  computed,
  afterNextRender,
  DestroyRef,
  effect,
  inject,
  Injector,
  signal,
  untracked,
  viewChild,
  linkedSignal,
} from '@angular/core';
import { Api, type Schemas } from '../api/api';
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
import { Explain } from '../shared/explain';
import { sourceText } from '../shared/source-text';
import { dollars, paymentSystems, systemName } from '../results/view';
import { Status } from '../shared/status';
import { PhraseLookup } from '../lookup/phrase-lookup';
import { typing } from '../shell/shortcuts';
import { afterPress } from '../shared/after-press';
import { bringIntoView, pageMoved, visibleBottom } from '../shared/bring-into-view';
import { narrowWindow } from '../shared/narrow-window';
import { CodeSearch } from './code-search';
import { ModifierPicker } from './modifier-picker';
import { type LineRate, LineRates, type Rates } from './line-rates';
import { PasteRows } from './paste-rows';
import { PlaceSearch } from './place-search';
import { PricePanel } from './price-panel';
import {
  blankLine,
  type ClinicianField,
  clinicianFields,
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
  type WorksheetField,
  years,
} from './model';
import { andList, fieldChanges, fieldNames, orList, sameLines } from './edit-words';
import { WorksheetStore } from './worksheet-store';

/** Fields a line shows only when its code needs them (WS-02). */
const conditional = ['charge', 'rentalMonth', 'patients'] as const;
type Conditional = (typeof conditional)[number];

const labels: Record<Conditional, string> = {
  charge: 'Charge',
  rentalMonth: 'Rental month',
  patients: 'Patients on the trip',
};

/** How long steady presses on a note's Undo, put under the pointer on purpose, are held back: double-click speed. */
const noteHold = 300;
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

type Located =
  | { readonly kind: 'none' }
  | { readonly kind: 'checking' }
  | { readonly kind: 'done'; readonly location: Schemas['LocationResponse'] }
  | { readonly kind: 'failed' };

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
    ModifierPicker,
    NgTemplateOutlet,
    PasteRows,
    PhraseLookup,
    PlaceSearch,
    PricePanel,
    Results,
    Status,
  ],
  templateUrl: './worksheet-page.html',
  styleUrls: ['./worksheet-page.scss', './claim-lines.scss'],
  host: { '(document:keydown)': 'key($event)', '(focusout)': 'fieldLeft()' },
})
export class WorksheetPage {
  private readonly api = inject(Api);
  protected readonly store = inject(WorksheetStore);
  protected readonly rates = inject(LineRates);
  protected readonly dollars = dollars;
  /** Why Price did nothing, beside its button, until the person changes something. */
  protected readonly notice = signal('');
  protected readonly preference = inject(DescriptionPreference);
  protected readonly account = inject(AccountService);
  private readonly search = viewChild(CodeSearch);
  /** Search with Foundry, once chosen: its dialog is loaded only then (AI-04). */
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
  /** Advanced pricing is open: by the person, or because its date is wrong and says why. */
  protected readonly advanced = linkedSignal<boolean, boolean>({
    source: () => this.problem('publishedAsOf', null) !== null,
    computation: (wrong, before) => wrong || before?.value === true,
  });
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
  protected readonly located = signal<Located>({ kind: 'none' });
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
  /** Whether any line's code depends on who provided it (WS-03), or a setting is already set. */
  protected readonly asksClinician = computed(
    () =>
      clinicianFields.some((f) => this.worksheet()[f] !== '') ||
      [...this.store.needs().values()].some(
        (n) =>
          typeof n.inputs === 'object' &&
          n.inputs.optional.some((i) => (clinicianFields as readonly string[]).includes(i.input)),
      ),
  );
  /** Whether a setting is set, or any line's payment system reads it: anesthesia ignores the practitioner (ADJ-01). */
  protected asks(field: ClinicianField): boolean {
    return (
      this.worksheet()[field] !== '' ||
      [...this.store.needs().values()].some(
        (n) => typeof n.inputs === 'object' && n.inputs.optional.some((i) => i.input === field),
      )
    );
  }

  /** Whether any line's code has a different conversion factor for qualifying APM participants (ADJ-10). */
  protected readonly asksQualifying = computed(
    () =>
      this.worksheet().qpStatus !== '' ||
      [...this.store.needs().values()].some(
        (n) =>
          typeof n.inputs === 'object' && n.inputs.optional.some((i) => i.input === 'qpStatus'),
      ),
  );
  /** What the place of service does for the claim as it stands (WS-03, PS-04). */
  protected readonly settingHint = computed(() => {
    const [setting, choices] = [this.worksheet().setting, this.settingChoices()];
    if (setting === 'asc' || setting === 'outpatientHospital') {
      return "The facility is paid an amount of its own, shown apart from the clinician's.";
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
    // What Price could not do is said until something changes.
    effect(() => {
      this.worksheet();
      untracked(() => {
        this.notice.set('');
      });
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
        const leading = this.leading;
        const said = leading ? [leading] : [];
        this.leading = '';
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
          this.say(said.join(' '), news.size === 0 && !leading);
          if (leading) {
            this.joinable = true;
          }
        }
      });
    });
    // Where the worksheet's ZIP code is, as pricing reads it (GEO-04). Looked up again only when the ZIP code or the date
    // changes, so other edits leave its live region quiet (WS-06).
    // A lookup that failed is tried again when a field is left and when an estimate arrives; what it said stays until the
    // answer comes, so typing moves nothing and the live region stays quiet.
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
      untracked(() => {
        const at = this.located();
        const again =
          (at.kind === 'failed' ||
            (at.kind === 'done' && at.location.reason?.reason === 'still_loading')) &&
          this.lookedUp === `${zip}|${date}`;
        this.lookedUp = `${zip}|${date}`;
        if (!again) {
          this.located.set({ kind: 'checking' });
        }
      });
      const subscription = this.api.resolveLocation(zip, date).subscribe({
        next: (location) => {
          this.located.set({ kind: 'done', location });
        },
        error: () => {
          this.located.set({ kind: 'failed' });
        },
      });
      cleanup(() => {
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

  protected addBlank(): void {
    const line = nextLine(this.worksheet());
    this.store.edit((ws) => ({ ...ws, lines: [...ws.lines, line] }));
    setTimeout(() => document.getElementById(this.id('code', line.key))?.focus());
  }

  protected setCode(key: string, value: string): void {
    this.typing('code', key);
    this.store.edit((ws) => setCode(ws, key, value.trim().toUpperCase()), `code:${key}`);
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
    this.store.edit((ws) => setLine(ws, key, change), `${field}:${key}`);
  }

  protected setWorksheet(
    field: 'zip' | 'state' | 'setting' | 'cbsa' | 'ccn' | 'publishedAsOf',
    value: string,
  ): void {
    this.typing(field, null);
    this.store.edit(
      (ws) =>
        field === 'zip'
          ? setPlace(ws, { zip: value, state: '' })
          : field === 'state'
            ? setPlace(ws, { state: value.toUpperCase() })
            : { ...ws, [field]: value },
      field === 'setting' ? null : `ws:${field}`,
    );
  }

  protected setRate(key: string, value: string): void {
    this.typing('suppliedRate', key);
    this.store.setRate(key, value);
  }

  protected setClinician(field: ClinicianField, value: string): void {
    this.typing(field, null);
    this.store.edit(
      (ws) => ({ ...ws, [field]: value }),
      field === 'mipsPercent' ? 'ws:mipsPercent' : null,
    );
  }

  protected setDeductible(year: string, change: Partial<Deductible>): void {
    if (change.remaining !== undefined) {
      this.typing(`remaining-${year}`, null);
    }
    this.store.edit(
      (ws) => {
        const before = ws.deductible[year] ?? { status: 'unknown', remaining: '' };
        return { ...ws, deductible: { ...ws.deductible, [year]: { ...before, ...change } } };
      },
      change.remaining !== undefined ? `remaining:${year}` : null,
    );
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
        `${left === 0 ? 'No lines' : left === 1 ? '1 line' : `${String(left)} lines`} left.` +
        // A blank line leaves no note.
        (this.store.removed().some((r) => r.line.key === key)
          ? ' Undo is in the note under the lines.'
          : ''),
    );
    this.afterRender(() => {
      const now = this.worksheet().lines;
      const next = now.at(Math.min(at, now.length - 1));
      this.moveTo(document.getElementById(next ? 'remove-' + next.key : 'add-line'));
    });
  }

  /**
   * Brings a removed line back, said for screen readers. While other notes remain, focus goes to the Undo that takes this
   * one's place, put where the pressed one was, so several lines come back without moving the finger or the eye; after the
   * last, focus goes to the line's code.
   */
  protected bringBack(key: string, event: Event): void {
    // The next Undo is put under the pointer on purpose: steady presses there act at double-click speed.
    if (this.locked() || this.justPressed(event, noteHold)) {
      return;
    }
    const notes = this.store.removed();
    const at = notes.findIndex((r) => r.line.key === key);
    const note = at < 0 ? undefined : notes[at];
    const pressedAt =
      event.currentTarget instanceof Element
        ? event.currentTarget.getBoundingClientRect().top
        : null;
    if (note) {
      this.addNews(key, (n) => `Line ${n} restored: ${this.summary(note.line)}`);
    }
    this.holdNotes();
    this.store.bringBack(key);
    this.pressed(event);
    this.afterRender(() => {
      const rest = this.store.removed();
      const next = rest.at(Math.min(at, rest.length - 1));
      const undo = next && document.getElementById('undo-remove-' + next.line.key);
      if (undo && pressedAt !== null) {
        this.last.to = undo;
        undo.focus({ preventScroll: true });
        window.scrollBy(0, undo.getBoundingClientRect().top - pressedAt);
        const box = undo.getBoundingClientRect();
        if (box.top < 0 || box.bottom > visibleBottom()) {
          bringIntoView(undo);
        }
        pageMoved(noteHold);
      } else {
        this.moveTo(undo ?? document.getElementById('code-' + key));
      }
    });
  }

  /**
   * Keeps the notes as tall as they were while the person works in them, so the page can always scroll the next Undo to
   * where the pressed one was, even at the page's end. A pointer press elsewhere acts on what it pressed first: the notes
   * give back their height only after its click. Focus moved elsewhere by a key gives it back at once.
   */
  private holdNotes(): void {
    const list = document.querySelector<HTMLElement>('.removed-notes');
    if (!list || list.style.minHeight) {
      return;
    }
    list.style.minHeight = `${String(list.offsetHeight)}px`;
    const outside = (target: EventTarget | null): boolean =>
      !(target instanceof Node) || !list.contains(target);
    const release = (): void => {
      document.removeEventListener('pointerdown', down, true);
      document.removeEventListener('focusin', focused);
      const height = list.offsetHeight;
      list.style.minHeight = '';
      if (list.isConnected && list.offsetHeight !== height) {
        pageMoved();
      }
    };
    // A click comes after its pointer-up, on touch in a later task: the notes wait for it, or a moment, so the press
    // acts on what was under it. A press that turns into scrolling has no click.
    let timer = 0;
    const clicked = (): void => {
      document.removeEventListener('click', clicked, true);
      clearTimeout(timer);
      setTimeout(release);
    };
    const up = (event: PointerEvent): void => {
      document.removeEventListener('pointerup', up, true);
      document.removeEventListener('pointercancel', up, true);
      if (event.type === 'pointercancel') {
        setTimeout(release);
      } else {
        document.addEventListener('click', clicked, true);
        timer = window.setTimeout(clicked, 400);
      }
    };
    const down = (event: PointerEvent): void => {
      if (outside(event.target)) {
        document.removeEventListener('pointerdown', down, true);
        document.removeEventListener('focusin', focused);
        document.addEventListener('pointerup', up, true);
        document.addEventListener('pointercancel', up, true);
      }
    };
    const focused = (event: FocusEvent): void => {
      if (outside(event.target)) {
        release();
      }
    };
    document.addEventListener('pointerdown', down, true);
    document.addEventListener('focusin', focused);
  }

  /** A line as the notes and announcements name it: its code, modifiers, date of service and units. */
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
  private say(text: string, after = false): void {
    // Fields that appear just after an Undo, Redo or Restore was said are added after it, once, so neither replaces the
    // other. What is said is set in a later task, so the addition waits its turn behind it.
    const now = Date.now();
    if (after && this.joinable && now - this.saidAt < 1000) {
      this.joinable = false;
      const joined = this.turn;
      setTimeout(() => {
        if (joined === this.turn) {
          this.appendix.set(text);
        }
      });
      return;
    }
    this.joinable = false;
    this.turn += 1;
    this.saidAt = now;
    this.appendix.set('');
    this.appeared.set('');
    setTimeout(() => {
      this.appeared.set(text);
    });
  }

  /** When something was last said, and whether fields that appear next are added to it. */
  private saidAt = 0;
  private joinable = false;
  /** Counts what was said, so an addition never joins a later message. */
  private turn = 0;
  /** Added to what was said, in a node of its own: the region is not atomic, so only the new text is read. */
  protected readonly appendix = signal('');

  /**
   * Says what an edit that is not typing did: the lines it took away at once, then a line it brought back with its
   * fields, once they are known.
   */
  private sayLines(
    before: readonly LineDraft[],
    came: 'restored' | ((key: string) => 'restored' | 'added'),
    first: string,
  ): void {
    const after = this.worksheet().lines;
    // A line a note offers back is named as the note names it.
    const offered = new Map(this.store.removed().map((r) => [r.line.key, r.line]));
    const gone = before
      .map((line, i) => ({ line, n: i + 1 }))
      .filter(({ line }) => !after.some((l) => l.key === line.key))
      .map(
        ({ line, n }) =>
          `Line ${String(n)} removed: ${this.summary(offered.get(line.key) ?? line)}.`,
      );
    const coming = after.filter((line) => !before.some((l) => l.key === line.key));
    for (const line of coming) {
      const how = typeof came === 'string' ? came : came(line.key);
      this.addNews(line.key, (n) => `Line ${n} ${how}: ${this.summary(line)}`);
    }
    // A priced line taken away is offered back in a note, as after Remove.
    const noted = before.some(
      (line) => offered.has(line.key) && !after.some((l) => l.key === line.key),
    );
    const now = [first, ...gone, noted ? 'Undo is in the note under the lines.' : '']
      .filter((s) => s !== '')
      .join(' ');
    if (coming.length > 0) {
      this.leading = now;
    } else if (now) {
      this.say(now);
      this.joinable = true;
    }
  }

  /** What to say for a line restored, copied or added, by key, once its fields are known; given its number. */
  private news = new Map<string, News>();
  /** Raised a second after news is held, so it is said even while the server is slow. */
  private readonly newsDue = signal(0);
  /** Said before the next news: lines the Edits Undo or Redo took away. */
  private leading = '';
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
    const before = new Map(this.worksheet().lines.map((l) => [l.key, l.code.trim()]));
    this.store.addFromSearch(item);
    const line = this.worksheet().lines.find(
      (l) => l.code === item.code && (before.get(l.key) ?? '') === '',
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

  /** Undoes or redoes an edit. Lines that come or go are said, and the button stays where it was when lines above it change. */
  protected undoEdit(event: Event): void {
    this.step(event, 'undo');
  }

  protected redoEdit(event: Event): void {
    this.step(event, 'redo');
  }

  private step(event: Event, way: 'undo' | 'redo'): void {
    if (
      this.locked() ||
      this.justPressed(event) ||
      !(way === 'undo' ? this.store.canUndo() : this.store.canRedo())
    ) {
      return;
    }
    const button = event.currentTarget instanceof HTMLElement ? event.currentTarget : null;
    const top = button?.getBoundingClientRect().top;
    const before = this.worksheet();
    // A line Redo brings back that a note offered was restored; one it adds again was added.
    const offered = new Set(this.store.removed().map((r) => r.line.key));
    if (way === 'undo') {
      this.store.undo();
    } else {
      this.store.redo();
    }
    const done = way === 'undo' ? 'Undone' : 'Redone';
    const changed = fieldChanges(before, this.worksheet());
    this.sayLines(
      before.lines,
      (key) => (way === 'undo' || offered.has(key) ? 'restored' : 'added'),
      changed.length > 0
        ? `${done}: ${changed.join(', ')}.`
        : sameLines(before.lines, this.worksheet().lines)
          ? `${done}.`
          : '',
    );
    this.afterRender(() => {
      if (button && top !== undefined) {
        const moved = button.getBoundingClientRect().top - top;
        if (moved !== 0) {
          window.scrollBy(0, moved);
        }
        const box = button.getBoundingClientRect();
        if (box.top < 0 || box.bottom > visibleBottom()) {
          button.scrollIntoView({ block: 'nearest' });
        }
        if (moved !== 0) {
          pageMoved();
        }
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

  /** Discards pending edits; what came back or went is said, and focus goes to the Edits Undo, which can take it back. */
  protected restoreInputs(event: Event): void {
    if (this.locked() || this.justPressed(event) || !this.store.markers().pending) {
      return;
    }
    const before = this.worksheet().lines;
    this.store.restore();
    this.pressed(event);
    this.sayLines(before, 'restored', 'Last priced inputs restored.');
    this.afterRender(() => {
      this.moveTo(document.getElementById('edits-undo'));
    });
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
    this.store.settle();
    this.setCode(key, next);
  }

  // Display.

  /** Reads a chosen CSV file in the browser and shows its preview; the file is never uploaded (WS-05). */
  protected importFile(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (file) {
      void this.paste().import(file);
    }
  }

  protected id(field: string, line: string | null): string {
    return line ? `${field}-${line}` : `worksheet-${field}`;
  }

  protected fieldLeft(): void {
    this.left.update((n) => n + 1);
  }

  protected leave(field: string, line: string | null): void {
    this.store.settle();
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
    const needs = this.store.needs().get(key)?.inputs;
    return typeof needs === 'object' ? needs : null;
  }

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

  protected unknownPlace(field: 'cbsa' | 'ccn', value: string | null): void {
    this.store.unknownPlaces.update((u) => ({ ...u, [field]: value ?? undefined }));
  }

  /** Prices without a ZIP code, on purpose: national rates, labeled so (WS-01). */
  protected useNational(on: boolean): void {
    if (this.locked()) {
      return;
    }
    this.store.national.set(on);
    this.notice.set('');
    if (!on) {
      document.getElementById(this.id('zip', null))?.focus();
    }
  }

  /** What a line still needs before Medicare's rate can show, as what to do; empty when nothing is missing. */
  protected wants(line: LineDraft): string {
    if (this.store.unknownPlace() !== null) {
      return this.store.unknownPlace() === 'ccn'
        ? 'Choose the hospital to see the rate'
        : 'Choose the county to see the rate';
    }
    const required = this.inputs(line.key)?.required ?? [];
    const input = required.find((i) => {
      switch (i.input) {
        case 'modifiers':
          return line.modifiers.length === 0;
        case 'zip':
          return !line.zip && !this.worksheet().zip.trim() && !this.worksheet().state;
        case 'ccn':
          // Its county stands in for a hospital that is not listed, and so does the area of a ZIP code.
          return (
            this.worksheet().ccn.trim() === '' &&
            this.worksheet().cbsa.trim() === '' &&
            this.worksheet().zip.trim() === ''
          );
        case 'cbsa':
          return this.worksheet().cbsa.trim() === '';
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
          ? `Add modifier ${orList(input.choices)} to see the rate`
          : 'Add a modifier to see the rate';
      case 'zip':
        return 'Add a ZIP code to see the rate';
      case 'ccn':
        return 'Choose the hospital to see the rate';
      case 'cbsa':
        return 'Choose the county to see the rate';
      case 'rentalMonth':
        return 'Enter the rental month to see the rate';
      case 'patients':
        return 'Enter the number of patients to see the rate';
      default:
        return this.store.wantsZip() && line.code.trim() !== '' && line.zip.trim() === ''
          ? 'Add a ZIP code to see the rate'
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

  /** Whether a rate shown is a range, for want of what decides it. */
  protected ranged(shown: Rates): boolean {
    return shown.rates.some((r) => r.to);
  }

  /** " for 3 units", after the rate's name, when the line has more than one. */
  protected forUnits(line: LineDraft): string {
    const units = line.units.trim();
    return units === '' || units === '1' ? '' : ` for ${units} units`;
  }

  /** Whether a line's date is outside every date its code can be priced for. */
  protected outsideDates(line: LineDraft): boolean {
    const dates = this.inputs(line.key)?.availablePricingDates ?? [];
    const day = line.dateOfService;
    return dates.length > 0 && day !== '' && !dates.some((d) => d.from <= day && day <= d.to);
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

  protected toggle(id: string): void {
    if (id.startsWith('why-')) {
      this.rules.load();
    }
    this.open.update((o) => {
      const next = new Set(o);
      if (!next.delete(id)) {
        next.add(id);
      }
      return next;
    });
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
    const wrong = this.store.problems();
    if (wrong.length > 0) {
      const first = wrong[0];
      const at = wrong.map((p) => p.line).find((key) => key !== null);
      this.notice.set(
        wrong.length === 1
          ? `${first.line === null ? '' : `Line ${String(this.position(first.line))}: `}${first.message}`
          : `${String(wrong.length)} fields need fixing before this can be priced. ${
              first.line === null || at === undefined
                ? first.message
                : `Start with line ${String(this.position(at))}.`
            }`,
      );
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

  /** Search with Foundry, chosen in search: the phrase, editable, then the preview (AI-04). */
  protected lookUp(phrase: string, items: readonly Schemas['SearchItem'][]): void {
    // A date from an upload is never sent to web search, so the lookup then asks for today (BULK-08).
    const date = this.store.searchDateMarked() ? today() : this.store.searchDate();
    this.lookupStart.set({ phrase, date, items });
  }
}
