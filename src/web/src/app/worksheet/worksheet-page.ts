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
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, type Schemas } from '../api/api';
import { DescriptionPreference, type DescriptionType } from '../core/descriptions';
import { AccountService } from '../core/account';
import { Rules } from '../core/rules';
import { inputShapes } from '../core/input-shapes';
import { Results } from '../results/results';
import { ClampedText } from '../shared/clamped-text';
import { Explain } from '../shared/explain';
import { sourceText } from '../shared/source-text';
import { paymentSystems, systemName } from '../results/view';
import { Status } from '../shared/status';
import { PhraseLookup } from '../lookup/phrase-lookup';
import { PriceSteps } from '../shell/price-steps';
import { typing } from '../shell/shortcuts';
import { bringIntoView, pageMoved } from '../shared/bring-into-view';
import { CodeSearch } from './code-search';
import { CountySearch } from './county-search';
import { HospitalSearch } from './hospital-search';
import { ModifierPicker } from './modifier-picker';
import { PasteRows } from './paste-rows';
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
  removeLine,
  setCode,
  setLine,
  setPlace,
  today,
  type WorksheetField,
  years,
} from './model';
import { WorksheetStore } from './worksheet-store';

/** Fields a line shows only when its code needs them (WS-02). */
const conditional = ['charge', 'rentalMonth', 'patients'] as const;
type Conditional = (typeof conditional)[number];

const labels: Record<Conditional, string> = {
  charge: 'Charge',
  rentalMonth: 'Rental month',
  patients: 'Patients on the trip',
};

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
    CountySearch,
    Explain,
    HospitalSearch,
    ModifierPicker,
    PasteRows,
    PhraseLookup,
    PriceSteps,
    Results,
    RouterLink,
    Status,
  ],
  templateUrl: './worksheet-page.html',
  styleUrl: './worksheet-page.scss',
  host: { '(document:keydown)': 'key($event)' },
})
export class WorksheetPage {
  private readonly api = inject(Api);
  protected readonly store = inject(WorksheetStore);
  /** The worksheet opened with no lines, so How to price starts open; later edits leave it as the person set it. */
  protected readonly startsEmpty = this.store.worksheet().lines.length === 0;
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

  protected readonly shapes = inputShapes;
  /** Today, for a line whose date of service is empty. */
  protected readonly today = today();
  protected readonly conditional = conditional;
  protected readonly labels = labels;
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
  private shownFields: ReadonlySet<string> | null = null;

  protected readonly years = computed(() => years(this.worksheet()));
  /**
   * Whether the deductible is asked: once a line has a date of service, whatever its code, since nearly every Part B
   * service uses it and a field that waits for each code's answer moves the page; or when one is already set.
   */
  protected readonly asksDeductible = computed(
    () => this.years().length > 0 || Object.keys(this.worksheet().deductible).length > 0,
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
  /** Whether any line's rate depends on the setting (WS-03, PS-04), or one is already chosen. */
  protected readonly asksSetting = computed(
    () => this.worksheet().setting !== '' || this.settingChoices().length > 0,
  );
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
  protected readonly needsCcn = computed(() =>
    [...this.store.needs().values()].some(
      (n) => typeof n.inputs === 'object' && n.inputs.required.some((i) => i.input === 'ccn'),
    ),
  );
  /** The hospital last chosen in the search, named beside its CCN while the CCN is unchanged. */
  protected readonly hospital = signal<Schemas['HospitalItem'] | null>(null);
  protected readonly county = signal<Schemas['CountyItem'] | null>(null);
  protected readonly needsCbsa = computed(() =>
    [...this.store.needs().values()].some(
      (n) => typeof n.inputs === 'object' && n.inputs.required.some((i) => i.input === 'cbsa'),
    ),
  );
  protected readonly needsZip = computed(() =>
    [...this.store.needs().values()].find(
      (n) => typeof n.inputs === 'object' && n.inputs.required.some((i) => i.input === 'zip'),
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
    // An estimate that arrives after the person left the worksheet is not brought into view when they come back.
    inject(DestroyRef).onDestroy(() => {
      this.store.dropReveal();
      this.store.undone.set(false);
    });
    // Announce conditional fields as they appear, not those already there when the page opens (WS-06).
    effect(() => {
      const lines = this.worksheet().lines;
      const needs = this.store.needs();
      const shown = new Map<string, { key: string; name: string }>();
      lines.forEach((line, i) => {
        for (const field of this.fields(line)) {
          shown.set(`${line.key}|${field}`, {
            key: line.key,
            name: `line ${String(i + 1)} ${labels[field].toLowerCase()}`,
          });
        }
      });
      untracked(() => {
        const before = this.shownFields;
        this.shownFields = new Set(shown.keys());
        const added = [...shown]
          .filter(([key]) => before && !before.has(key))
          .map(([, field]) => field);
        // A line restored, copied or added says so, with its fields, once its inputs are known; other fields that appeared
        // are named together.
        const waiting = new Map<string, (n: string) => string>();
        const news = new Map<string, (n: string) => string>();
        for (const [key, text] of this.news) {
          const line = lines.find((l) => l.key === key);
          const known = needs.get(key)?.inputs;
          if (
            line &&
            (known === 'loading' ||
              (known === undefined &&
                matches(inputShapes.code, line.code) &&
                /^\d{4}-\d{2}-\d{2}$/.test(line.dateOfService)))
          ) {
            waiting.set(key, text);
          } else if (line) {
            news.set(key, text);
          }
        }
        this.news = waiting;
        const said = [...news].map(([key, text]) => {
          const n = String(lines.findIndex((l) => l.key === key) + 1);
          const names = added
            .filter((f) => f.key === key)
            .map((f) => f.name.replace(/^line \d+ /, ''));
          return `${text(n)}${names.length > 0 ? `, with its ${names.join(' and ')}` : ''}.`;
        });
        const others = added
          .filter((f) => !news.has(f.key) && !waiting.has(f.key))
          .map((f) => f.name);
        if (others.length > 0) {
          said.push(`Added ${others.join(', ')}.`);
        }
        if (said.length > 0) {
          this.say(said.join(' '));
        }
      });
    });
    // Where the worksheet's ZIP code is, as pricing reads it (GEO-04). Looked up again only when the ZIP code or the date
    // changes, so other edits leave its live region quiet (WS-06).
    // A lookup that failed is tried again on the next edit and when an estimate arrives.
    effect(() => {
      this.worksheet();
      this.store.priced();
      untracked(() => {
        if (this.located().kind === 'failed') {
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
        this.located.set({ kind: 'checking' });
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
   * The button that last acted, the element it moved focus to, and when. A second press at once on either, such as a
   * double click or Enter pressed twice, is not taken for another; a press on any other control acts. A second press
   * of the pointer on what moved under it is held back by bringIntoView's guard (DSN-09).
   */
  private last: { from: EventTarget | null; to: Element | null; at: number } = {
    from: null,
    to: null,
    at: 0,
  };

  private pressed(event: Event | undefined): void {
    this.last = { from: event?.currentTarget ?? null, to: null, at: Date.now() };
    pageMoved();
  }

  private justPressed(event: Event): boolean {
    const on = event.currentTarget;
    return (
      on !== null &&
      Date.now() - this.last.at < 500 &&
      (on === this.last.from || on === this.last.to)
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
    if (box.top < 0 || box.bottom > window.innerHeight) {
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

  /** A county chosen in the search enters its CBSA (WS-01). */
  protected chooseCounty(item: Schemas['CountyItem']): void {
    this.county.set(item);
    this.setWorksheet('cbsa', item.cbsa);
  }

  /** A hospital chosen in the search enters its CCN (PS-06). */
  protected chooseHospital(item: Schemas['HospitalItem']): void {
    this.hospital.set(item);
    this.setWorksheet('ccn', item.ccn);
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
      this.typing('remaining', null);
    }
    this.store.edit(
      (ws) => {
        const before = ws.deductible[year] ?? { status: 'unknown', remaining: '' };
        return { ...ws, deductible: { ...ws.deductible, [year]: { ...before, ...change } } };
      },
      change.remaining !== undefined ? `remaining:${year}` : null,
    );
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
        `${left === 0 ? 'No lines' : left === 1 ? '1 line' : `${String(left)} lines`} left. ` +
        'Undo is in the note under the lines.',
    );
    this.afterRender(() => {
      const now = this.worksheet().lines;
      const next = now.at(Math.min(at, now.length - 1));
      this.moveTo(
        document.getElementById(next ? 'remove-' + next.key : 'add-line') ??
          document.getElementById('add-first-line'),
      );
    });
  }

  /**
   * Brings a removed line back, said for screen readers. While other notes remain, focus goes to the Undo that takes this
   * one's place, put where the pressed one was, so several lines come back without moving the finger or the eye; after the
   * last, focus goes to the line's code.
   */
  protected bringBack(key: string, event: Event): void {
    if (this.locked() || this.justPressed(event)) {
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
      this.news.set(key, (n) => `Line ${n} restored: ${this.summary(note.line)}`);
    }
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
        pageMoved();
      } else {
        this.moveTo(undo ?? document.getElementById('code-' + key));
      }
    });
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
  private say(text: string): void {
    this.appeared.set('');
    setTimeout(() => {
      this.appeared.set(text);
    });
  }

  /** What to say for a line restored, copied or added, by key, once its fields are known; given its number. */
  private news = new Map<string, (n: string) => string>();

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
      this.news.set(line.key, (n) => `Line ${n} added: ${this.summary(line)}`);
    }
    this.afterRender(() => {
      const search = document.getElementById('code-search');
      const box = search?.getBoundingClientRect();
      if (box && (box.top < 0 || box.bottom > window.innerHeight)) {
        search?.scrollIntoView({ block: 'nearest' });
      }
    });
  }

  /** Undoes or redoes an edit; the button stays in view when lines above it come or go. */
  protected undoEdit(event: Event): void {
    this.store.undo();
    this.keepInView(event);
  }

  protected redoEdit(event: Event): void {
    this.store.redo();
    this.keepInView(event);
  }

  private keepInView(event: Event): void {
    const button = event.currentTarget;
    this.afterRender(() => {
      if (button instanceof HTMLElement) {
        const box = button.getBoundingClientRect();
        if (box.top < 0 || box.bottom > window.innerHeight) {
          button.scrollIntoView({ block: 'nearest' });
          pageMoved();
        }
      }
    });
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
      this.news.set(copy.key, (n) => `Line ${n} added, a copy of line ${String(from)}`);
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

  protected leave(field: string, line: string | null): void {
    this.store.settle();
    const id = this.id(field, line);
    this.touched.update((t) => new Set(t).add(id));
    this.quiet.update((q) => {
      const next = new Set(q);
      next.delete(id);
      return next;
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

  protected item(code: string): Schemas['SearchItem'] | null {
    const item = this.store.found().get(code.trim().toUpperCase());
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

  protected price(): void {
    if (this.locked()) {
      return;
    }
    this.attempted.set(true);
    this.quiet.set(new Set());
    if (this.store.problems().length > 0) {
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
