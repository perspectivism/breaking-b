import { Component, computed, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subject, catchError, debounceTime, map, of, switchMap } from 'rxjs';
import { Api, type Schemas } from '../api/api';

type Found =
  | { readonly kind: 'idle' }
  | { readonly kind: 'loading' }
  | { readonly kind: 'done'; readonly items: readonly Schemas['HospitalItem'][] }
  | { readonly kind: 'failed' };

/**
 * Finds the hospital outpatient department's hospital by name, CCN or NPI (PS-06), as a combobox: choosing one
 * enters its CCN, which sets the wage index. The page gives the box, hospital-search, its label and its hint,
 * hospital-search-hint.
 */
@Component({
  selector: 'app-hospital-search',
  styleUrl: './code-search.scss',
  template: `
    <div class="combo">
      <input
        #box
        id="hospital-search"
        type="search"
        role="combobox"
        autocomplete="off"
        spellcheck="false"
        aria-autocomplete="list"
        aria-controls="hospital-results"
        aria-describedby="hospital-search-hint"
        placeholder="Hospital name, CCN or NPI"
        maxlength="100"
        [disabled]="disabled()"
        [attr.aria-expanded]="open()"
        [attr.aria-activedescendant]="active() >= 0 ? 'hospital-option-' + active() : null"
        [value]="query()"
        (input)="type(box.value)"
        (keydown)="key($event)"
        (blur)="open.set(false); focused.set(false)"
        (focus)="open.set(items().length > 0); focused.set(true)"
      />
      <ul id="hospital-results" role="listbox" aria-label="Hospitals found" [hidden]="!open()">
        @for (item of items(); track item.ccn; let i = $index) {
          <!-- Options take no focus: the box keeps it, and arrow keys and Enter choose (WAI-ARIA combobox pattern). -->
          <!-- eslint-disable-next-line @angular-eslint/template/click-events-have-key-events, @angular-eslint/template/interactive-supports-focus -->
          <li
            role="option"
            [id]="'hospital-option-' + i"
            [attr.aria-selected]="i === active()"
            (mousedown)="$event.preventDefault()"
            (click)="choose(item)"
          >
            <span class="code">{{ item.ccn }}</span>
            <span class="text">{{ item.name }}</span>
          </li>
        }
      </ul>
      @if (message(); as message) {
        <p class="message">{{ message }}</p>
      }
    </div>
    <p class="visually-hidden" role="status">{{ status() }}</p>
  `,
})
export class HospitalSearch {
  private readonly api = inject(Api);
  private readonly queries = new Subject<string>();

  /** The date of service: the impact file for its year is searched. */
  readonly date = input.required<string>();
  readonly disabled = input(false);
  readonly chosen = output<Schemas['HospitalItem']>();

  protected readonly query = signal('');
  protected readonly found = signal<Found>({ kind: 'idle' });
  protected readonly open = signal(false);
  protected readonly focused = signal(false);
  protected readonly active = signal(-1);
  protected readonly items = computed(() => {
    const found = this.found();
    return found.kind === 'done' ? found.items : [];
  });
  protected readonly message = computed(() => {
    if (!this.focused()) {
      return null;
    }
    const found = this.found();
    if (found.kind === 'failed') {
      return 'Search is unavailable. Enter the CCN instead.';
    }
    return found.kind === 'done' && found.items.length === 0
      ? 'No hospitals match. Check the spelling, or enter the CCN.'
      : null;
  });
  protected readonly status = computed(() => {
    const found = this.found();
    switch (found.kind) {
      case 'loading':
        return 'Searching…';
      case 'failed':
        return 'Search is unavailable. Enter the CCN instead.';
      case 'done':
        return found.items.length === 0
          ? 'No hospitals match. Check the spelling, or enter the CCN.'
          : `${String(found.items.length)} ${found.items.length === 1 ? 'hospital' : 'hospitals'} found.`;
      default:
        return '';
    }
  });

  constructor() {
    this.queries
      .pipe(
        debounceTime(150),
        switchMap((q) =>
          q.trim() === ''
            ? of<Found>({ kind: 'idle' })
            : this.api.searchHospitals(q.trim(), this.date()).pipe(
                map((r): Found => ({ kind: 'done', items: r.items })),
                catchError(() => of<Found>({ kind: 'failed' })),
              ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((found) => {
        this.found.set(found);
        this.active.set(-1);
        this.open.set(found.kind === 'done' && found.items.length > 0);
      });
  }

  protected type(text: string): void {
    this.query.set(text);
    this.found.set(text.trim() === '' ? { kind: 'idle' } : { kind: 'loading' });
    this.queries.next(text);
  }

  protected key(event: KeyboardEvent): void {
    const count = this.items().length;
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
          this.choose(this.items()[this.active()]);
        }
        break;
      case 'Escape':
        if (this.open()) {
          event.preventDefault();
          this.open.set(false);
        } else {
          this.type('');
        }
        break;
    }
  }

  protected choose(item: Schemas['HospitalItem']): void {
    this.chosen.emit(item);
    this.type('');
    this.open.set(false);
  }
}
