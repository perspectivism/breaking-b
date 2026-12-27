import {
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { EMPTY, Subject, catchError, debounceTime, map, of, switchMap } from 'rxjs';
import { Api } from '../api/api';
import { inputShapes } from '../core/input-shapes';
import { matches } from './model';
import { distinctModifiers } from './modifier-choices';

interface Option {
  readonly code: string;
  readonly description: string;
  /** What its place at the top of the list means; empty for one a search found. */
  readonly note: string;
}

/** The modifiers written in the field, in order, in uppercase. */
function tokens(text: string): string[] {
  return text
    .split(/[\s,]+/)
    .filter((m) => m !== '')
    .map((m) => m.toUpperCase());
}

/**
 * A line's modifiers (MOD-02): a text field, as DSN-09 asks, that is also a combobox with a multi-select list. The
 * list shows each modifier's code and description: first those the line's payment system publishes separate amounts
 * for, marked, then every modifier in effect that matches the word being typed. Choosing one adds it to
 * the field, or removes it if already there; the list stays open for the next.
 */
@Component({
  selector: 'app-modifier-picker',
  styleUrl: './modifier-picker.scss',
  template: `
    <div class="combo">
      <input
        [id]="fieldId()"
        type="text"
        role="combobox"
        autocomplete="off"
        spellcheck="false"
        autocapitalize="characters"
        aria-autocomplete="list"
        [attr.aria-controls]="fieldId() + '-list'"
        [attr.aria-expanded]="open()"
        [attr.aria-activedescendant]="active() >= 0 ? fieldId() + '-option-' + active() : null"
        [attr.aria-label]="label()"
        [attr.aria-invalid]="invalid() ? true : null"
        [attr.aria-describedby]="describedBy()"
        [value]="text()"
        [readOnly]="readOnly()"
        (input)="type($any($event.target).value)"
        (keydown)="key($event)"
        (focus)="show()"
        (blur)="hide()"
      />
      <ul
        [id]="fieldId() + '-list'"
        role="listbox"
        aria-multiselectable="true"
        tabindex="-1"
        [attr.aria-label]="'Modifiers for line ' + line()"
        [hidden]="!open()"
      >
        @for (option of options(); track option.code; let i = $index) {
          <!-- Options take no focus: the field keeps it, and arrow keys and Enter choose (WAI-ARIA combobox pattern). -->
          <!-- eslint-disable-next-line @angular-eslint/template/click-events-have-key-events, @angular-eslint/template/interactive-supports-focus -->
          <li
            role="option"
            [id]="fieldId() + '-option-' + i"
            [class.active]="i === active()"
            [attr.aria-selected]="chosen().includes(option.code)"
            (mousedown)="$event.preventDefault()"
            (click)="toggle(option.code)"
          >
            <span class="check" aria-hidden="true">{{
              chosen().includes(option.code) ? '✓' : ''
            }}</span>
            <span class="code">{{ option.code }}</span>
            <span class="text">
              {{ option.description }}
              @if (option.note) {
                <span class="note">{{ option.note }}</span>
              }
            </span>
          </li>
        }
      </ul>
      @if (open() && options().length === 0) {
        <p class="message">{{ message() }}</p>
      }
    </div>
    <p class="visually-hidden" role="status">{{ said() }}</p>
  `,
})
export class ModifierPicker {
  private readonly api = inject(Api);
  private readonly words = new Subject<string>();

  /** The field's ID, which its label names. */
  readonly fieldId = input.required<string>();
  /** The line's number, for the field's and the list's names. */
  readonly line = input.required<number>();
  /** The date of service: modifiers not in effect then are left out. */
  readonly date = input.required<string>();
  readonly value = input.required<readonly string[]>();
  /** The modifiers the line's payment system publishes separate amounts for. */
  readonly recommended = input<readonly string[]>([]);
  /** Those that also change the rate, but that the line can do without. */
  readonly others = input<readonly string[]>([]);
  readonly readOnly = input(false);
  readonly invalid = input(false);
  readonly describedBy = input<string | null>(null);
  /** The field's text after an edit. */
  readonly changed = output<string>();
  readonly left = output();

  protected readonly label = computed(
    () => `Line ${String(this.line())} modifiers, separated by spaces`,
  );
  protected readonly open = signal(false);
  /** The modifier the arrow keys marked, which stays marked as the search's matches join the list. */
  private readonly marked = signal<string | null>(null);
  protected readonly active = computed(() =>
    this.options().findIndex((o) => o.code === this.marked()),
  );
  /** What the field holds, with the word being typed. */
  protected readonly text = signal('');
  /** Whether the last edit was typed here: a modifier typed whole is not chosen until the person moves on from it. */
  private readonly typing = signal(false);
  /** The word being typed: the text after the last space, if any; a whole modifier left in the field is none. */
  private readonly word = computed(() => {
    const last = /\S$/.test(this.text()) ? (tokens(this.text()).at(-1) ?? '') : '';
    return this.typing() || !matches(inputShapes.modifier, last) ? last : '';
  });
  /** The modifiers the field has, but for the word being typed. */
  protected readonly chosen = computed(() => {
    const all = tokens(this.text());
    return this.word() === '' ? all : all.slice(0, -1);
  });
  private readonly described = signal<ReadonlyMap<string, string>>(new Map());
  private readonly found = signal<readonly Option[] | 'failed'>([]);
  /** Whether the answer for the word being typed is still to come. */
  private readonly asking = signal(false);
  protected readonly said = signal('');

  /** Recommended first, then those already chosen, matching the word being typed; then the search's matches. */
  protected readonly options = computed((): Option[] => {
    const word = this.word();
    const descriptions = this.described();
    const listed = (code: string, note: string): Option => ({
      code,
      description: descriptions.get(code) ?? '',
      note,
    });
    const rated = [...this.recommended(), ...this.others()];
    const shown = [
      ...this.recommended().map((code) => listed(code, 'Recommended for this code')),
      ...this.others().map((code) => listed(code, 'Changes the rate for this code')),
      ...[...new Set(this.chosen())]
        .filter((code) => !rated.includes(code))
        .map((code) => listed(code, '')),
    ].filter(
      (o) => word === '' || o.code.startsWith(word) || o.description.toUpperCase().includes(word),
    );
    const found = this.found();
    const others = word === '' || found === 'failed' ? [] : found;
    return [...shown, ...others.filter((o) => !shown.some((r) => r.code === o.code))];
  });

  protected readonly message = computed(() => {
    if (this.asking()) {
      return 'Searching…';
    }
    if (this.found() === 'failed') {
      return 'Modifier search is unavailable. Type the modifiers, separated by spaces.';
    }
    const word = this.word();
    if (word === '') {
      return 'Type a modifier or words from its description.';
    }
    // A whole modifier no list has is not misspelled: it may be one no Medicare list loaded here names.
    return matches(inputShapes.modifier, word)
      ? `${word} is in no list Breaking B has for this date. You can keep it: if it stops the price, the line says why.`
      : 'No modifiers match. Check the spelling.';
  });

  constructor() {
    // An edit made elsewhere, such as Undo, replaces the text; the field's own edits leave it as typed.
    effect(() => {
      const value = this.value();
      untracked(() => {
        if (tokens(this.text()).join(' ') !== value.join(' ')) {
          this.typing.set(false);
          this.text.set(value.join(' '));
        }
      });
    });

    // The descriptions of the recommended modifiers, and of the chosen once the list is open, each looked up once.
    effect(() => {
      const date = this.date();
      const codes = [
        ...this.recommended(),
        ...(this.open() ? [...this.others(), ...this.chosen()] : []),
      ];
      for (const code of new Set(codes)) {
        if (untracked(this.described).has(code)) {
          continue;
        }
        // Marked before the answer, so a code is asked for once.
        untracked(() => {
          this.described.update((m) => new Map(m).set(code, ''));
        });
        this.api.searchModifiers(code, date).subscribe({
          next: (r) => {
            const item = r.items.find((i) => i.code === code);
            this.described.update((m) =>
              new Map(m).set(code, item?.description ?? item?.shortDescription ?? ''),
            );
          },
          error: () => undefined,
        });
      }
    });

    this.words
      .pipe(
        debounceTime(150),
        // Nothing typed: no request, and one still on its way is dropped.
        switchMap((word) =>
          word === ''
            ? EMPTY
            : this.api.searchModifiers(word, this.date()).pipe(
                map((r) =>
                  r.items.map((i) => ({
                    code: i.code,
                    description: i.description ?? i.shortDescription ?? '',
                    note: '',
                  })),
                ),
                catchError(() => of('failed' as const)),
              ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((found) => {
        this.asking.set(false);
        this.found.set(found);
        if (found !== 'failed' && this.open()) {
          const count = this.options().length;
          this.said.set(`${String(count)} ${count === 1 ? 'modifier' : 'modifiers'} in the list.`);
        }
      });
  }

  protected show(): void {
    if (!this.readOnly() && !this.open()) {
      this.open.set(true);
      // Back in a field whose word is not whole: its matches again.
      if (this.word() !== '') {
        this.search();
      }
    }
  }

  protected hide(): void {
    this.open.set(false);
    this.marked.set(null);
    this.typing.set(false);
    // A search still on its way is for a field that was left.
    this.asking.set(false);
    this.words.next('');
    this.found.set([]);
    // A modifier counts once: one typed or pasted twice is dropped as the field is left.
    const written = tokens(this.text());
    const once = distinctModifiers(written);
    if (once.length < written.length && !this.readOnly()) {
      this.text.set(once.join(' '));
      this.said.set('A repeated modifier was removed.');
      this.changed.emit(this.text());
    }
    this.left.emit();
  }

  protected type(typed: string): void {
    const text = typed.toUpperCase();
    this.typing.set(true);
    this.text.set(text);
    this.open.set(true);
    this.marked.set(null);
    this.search();
    this.changed.emit(text);
  }

  protected key(event: KeyboardEvent): void {
    const count = this.options().length;
    switch (event.key) {
      case 'ArrowDown':
      case 'ArrowUp':
        event.preventDefault();
        this.show();
        if (count > 0) {
          const step = event.key === 'ArrowDown' ? 1 : -1;
          const from = this.active() < 0 && step < 0 ? 0 : this.active();
          this.marked.set(this.options()[(from + step + count) % count].code);
        }
        break;
      case 'Enter':
        // Ctrl or Cmd + Enter prices the worksheet; plain Enter chooses the active option.
        if (this.open() && this.active() >= 0 && !event.ctrlKey && !event.metaKey) {
          event.preventDefault();
          this.toggle(this.options()[this.active()].code);
        }
        break;
      case 'Escape':
        if (this.open()) {
          event.preventDefault();
          this.open.set(false);
        }
        break;
    }
  }

  /** Searches for the word being typed; with none, the list holds only the recommended and chosen. */
  private search(): void {
    this.asking.set(this.word() !== '');
    if (this.word() === '') {
      this.found.set([]);
    }
    this.words.next(this.word());
  }

  /** Adds the modifier in place of the word being typed, or removes it if the field has it. */
  protected toggle(code: string): void {
    if (this.readOnly()) {
      return;
    }
    const kept = this.chosen();
    // Typed whole and then chosen, it is added, also where the field has it already.
    const typed = this.word() === code;
    const removing = !typed && kept.includes(code);
    const next = removing ? kept.filter((m) => m !== code) : distinctModifiers([...kept, code]);
    const text = next.length > 0 ? `${next.join(' ')} ` : '';
    this.typing.set(false);
    this.text.set(text);
    this.said.set(`${code} ${removing ? 'removed' : 'added'}.`);
    this.marked.set(null);
    this.search();
    this.changed.emit(text);
  }
}
