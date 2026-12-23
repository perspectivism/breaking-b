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
import { type Observable, Subject, catchError, debounceTime, map, of, switchMap } from 'rxjs';
import { Api } from '../api/api';

/** A place found: the identifier pricing uses, and what a person knows it by. */
export interface Place {
  /** A hospital's CCN, or the CBSA a county lies in. */
  readonly id: string;
  readonly name: string;
  /** More that tells two places apart, such as the name of a county's area. */
  readonly more: string;
  /** Another identifier it was found by: a hospital's NPI, or a county's FIPS code. */
  readonly by: string | null;
}

type Found =
  | { readonly kind: 'idle' }
  | { readonly kind: 'loading' }
  | { readonly kind: 'done'; readonly places: readonly Place[]; readonly listed: boolean }
  | { readonly kind: 'failed' };

/** What each kind of search calls the places it finds, one and several. */
const words = {
  county: { one: 'county', several: 'counties', id: 'CBSA' },
  hospital: { one: 'hospital', several: 'hospitals', id: 'CCN' },
} as const;

/**
 * One box for a hospital or an area (PS-06, WS-01), as the code search is for a code: type a name, or the identifier
 * itself, and choose from CMS's list. The box holds the identifier pricing uses once one is chosen, with the name under
 * it. What is typed goes to the worksheet as it is, so text that is no identifier is never priced with, and says so
 * once the box is left.
 */
@Component({
  selector: 'app-place-search',
  styleUrl: './code-search.scss',
  template: `
    <div class="combo">
      <input
        #box
        [id]="fieldId()"
        type="search"
        role="combobox"
        autocomplete="off"
        autocapitalize="characters"
        spellcheck="false"
        aria-autocomplete="list"
        [attr.aria-controls]="fieldId() + '-results'"
        [attr.aria-describedby]="describedBy()"
        [attr.aria-invalid]="invalid() ? true : null"
        [placeholder]="placeholder()"
        maxlength="100"
        [readOnly]="disabled()"
        [attr.aria-expanded]="open()"
        [attr.aria-activedescendant]="active() >= 0 ? fieldId() + '-option-' + active() : null"
        [value]="value()"
        (input)="type(box.value)"
        (keydown)="key($event)"
        (blur)="leave()"
        (focus)="open.set(places().length > 0 && !named()); focused.set(true)"
      />
      <ul
        [id]="fieldId() + '-results'"
        role="listbox"
        [attr.aria-label]="kind() === 'hospital' ? 'Hospitals found' : 'Counties found'"
        [hidden]="!open()"
      >
        @for (place of places(); track place.id + place.name; let i = $index) {
          <!-- Options take no focus: the box keeps it, and arrow keys and Enter choose (WAI-ARIA combobox pattern). -->
          <!-- eslint-disable-next-line @angular-eslint/template/click-events-have-key-events, @angular-eslint/template/interactive-supports-focus -->
          <li
            role="option"
            [id]="fieldId() + '-option-' + i"
            [attr.aria-selected]="i === active()"
            (mousedown)="$event.preventDefault()"
            (click)="choose(place)"
          >
            <span class="code">{{ place.id }}</span>
            <span class="text">{{ place.name }}{{ place.more ? ' · ' + place.more : '' }}</span>
          </li>
        }
      </ul>
      @if (focused() && trouble(); as message) {
        <p class="message">{{ message }}</p>
      }
    </div>
    @if (named(); as place) {
      <p class="named fade">
        <span aria-hidden="true">✓</span> {{ place.name }}{{ place.more ? ' · ' + place.more : '' }}
      </p>
    }
    <p class="visually-hidden" role="status">{{ status() }}</p>
  `,
})
export class PlaceSearch {
  private readonly api = inject(Api);
  private readonly queries = new Subject<string>();

  readonly kind = input.required<keyof typeof words>();
  readonly fieldId = input.required<string>();
  /** The worksheet's value: an identifier, or what is being typed. */
  readonly value = input.required<string>();
  /** The date of service: CMS's list for its year is searched. */
  readonly date = input.required<string>();
  readonly placeholder = input('');
  readonly disabled = input(false);
  readonly invalid = input(false);
  readonly describedBy = input<string | null>(null);
  /** Every change, typed or chosen, as the worksheet's new value. */
  readonly changed = output<string>();
  readonly left = output();
  /** What was typed whole although CMS lists no such place, or null: it is never priced with (PS-06). */
  readonly unknown = output<string | null>();

  protected readonly found = signal<Found>({ kind: 'idle' });
  protected readonly open = signal(false);
  protected readonly focused = signal(false);
  protected readonly active = signal(-1);
  /** The place chosen, or found for an identifier typed whole or restored with the worksheet. */
  private readonly place = signal<Place | null>(null);
  protected readonly named = computed(() => {
    const place = this.place();
    return place && place.id === this.value().trim().toUpperCase() ? place : null;
  });
  protected readonly places = computed(() => {
    const found = this.found();
    return found.kind === 'done' ? found.places : [];
  });
  protected readonly trouble = computed(() => {
    const found = this.found();
    const { several, id } = words[this.kind()];
    if (found.kind === 'failed') {
      return `Search is unavailable. Enter the ${id} instead.`;
    }
    return found.kind === 'done' && found.places.length === 0
      ? `No ${several} match. Check the spelling, or enter the ${id}.`
      : null;
  });
  protected readonly status = computed(() => {
    const found = this.found();
    const { one, several } = words[this.kind()];
    const place = this.named();
    if (place) {
      return `${place.name} chosen.`;
    }
    switch (found.kind) {
      case 'loading':
        return 'Searching…';
      case 'failed':
        return this.trouble() ?? '';
      case 'done':
        return (
          this.trouble() ??
          `${String(found.places.length)} ${found.places.length === 1 ? one : several} found.`
        );
      default:
        return '';
    }
  });

  constructor() {
    // A value from elsewhere, such as a restored draft or an Undo, is looked up for its name; the list stays shut.
    effect(() => {
      const value = this.value();
      untracked(() => {
        if (value.trim() !== '' && !this.focused() && !this.named()) {
          this.queries.next(value);
        }
      });
    });
    this.queries
      .pipe(
        debounceTime(150),
        switchMap((text) =>
          text.trim() === ''
            ? of<Found>({ kind: 'idle' })
            : this.search(text.trim()).pipe(
                map((found): Found => ({ kind: 'done', ...found })),
                catchError(() => of<Found>({ kind: 'failed' })),
              ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((found) => {
        this.found.set(found);
        this.active.set(-1);
        // An identifier typed whole needs no choosing.
        const typed = this.value().trim().toUpperCase();
        const exact = found.kind === 'done' ? found.places.find((p) => p.id === typed) : undefined;
        if (exact) {
          // A CBSA typed or restored is the area, not the first of its counties.
          this.place.set(
            this.kind() === 'county'
              ? { ...exact, name: exact.more || `Area ${exact.id}`, more: '' }
              : exact,
          );
        }
        this.unknown.emit(
          found.kind === 'done' && found.listed && typed !== '' && !exact ? typed : null,
        );
        this.open.set(this.focused() && !exact && this.places().length > 0);
        // An NPI or a county's FIPS code typed whole names one place: it is chosen.
        const other = found.kind === 'done' && !exact ? found.places[0] : undefined;
        if (other?.by === typed) {
          this.choose(other);
        }
      });
  }

  private search(
    text: string,
  ): Observable<{ readonly places: readonly Place[]; readonly listed: boolean }> {
    return this.kind() === 'hospital'
      ? this.api.searchHospitals(text, this.date()).pipe(
          map((r) => ({
            listed: r.listed,
            places: r.items.map((h) => ({
              id: h.ccn,
              name: h.name,
              more: '',
              by: h.matched === 'npi' ? text : null,
            })),
          })),
        )
      : this.api.searchCounties(text, this.date()).pipe(
          map((r) => ({
            listed: r.listed,
            places: r.items.map((c) => ({
              id: c.cbsa,
              name: `${c.name}, ${c.state}`,
              more: c.cbsaName ?? '',
              by: c.fips,
            })),
          })),
        );
  }

  protected type(text: string): void {
    this.changed.emit(text);
    this.found.set(text.trim() === '' ? { kind: 'idle' } : { kind: 'loading' });
    this.open.set(false);
    this.queries.next(text);
  }

  protected leave(): void {
    this.open.set(false);
    this.focused.set(false);
    this.left.emit();
  }

  protected key(event: KeyboardEvent): void {
    const count = this.places().length;
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        this.open.set(count > 0);
        this.active.set(count === 0 ? -1 : (this.active() + 1) % count);
        break;
      case 'ArrowUp':
        event.preventDefault();
        this.open.set(count > 0);
        this.active.set(count === 0 ? -1 : (this.active() - 1 + count) % count);
        break;
      case 'Enter':
        if (this.open() && this.active() >= 0) {
          event.preventDefault();
          this.choose(this.places()[this.active()]);
        }
        break;
      case 'Escape':
        if (this.open()) {
          event.preventDefault();
          this.open.set(false);
        } else if (!this.disabled()) {
          event.preventDefault();
          this.type('');
        }
        break;
    }
  }

  protected choose(place: Place): void {
    if (this.disabled()) {
      return;
    }
    this.place.set(place);
    this.changed.emit(place.id);
    this.unknown.emit(null);
    this.found.set({ kind: 'done', places: [place], listed: true });
    this.open.set(false);
    this.active.set(-1);
  }
}
