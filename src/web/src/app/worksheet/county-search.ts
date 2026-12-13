import { Component, computed, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subject, catchError, debounceTime, map, of, switchMap } from 'rxjs';
import { Api, type Schemas } from '../api/api';

type Found =
  | { readonly kind: 'idle' }
  | { readonly kind: 'loading' }
  | { readonly kind: 'done'; readonly items: readonly Schemas['CountyItem'][] }
  | { readonly kind: 'failed' };

/**
 * Finds a county by name and state, or by FIPS code (WS-01), as a combobox: choosing one enters the CBSA CMS's
 * crosswalk places it in, which sets the wage index. The page gives the box, county-search, its label and its hint,
 * county-search-hint.
 */
@Component({
  selector: 'app-county-search',
  styleUrl: './code-search.scss',
  template: `
    <div class="combo">
      <input
        #box
        id="county-search"
        type="search"
        role="combobox"
        autocomplete="off"
        spellcheck="false"
        aria-autocomplete="list"
        aria-controls="county-results"
        aria-describedby="county-search-hint"
        placeholder="County and state, or FIPS code"
        maxlength="100"
        [disabled]="disabled()"
        [attr.aria-expanded]="open()"
        [attr.aria-activedescendant]="active() >= 0 ? 'county-option-' + active() : null"
        [value]="query()"
        (input)="type(box.value)"
        (keydown)="key($event)"
        (blur)="open.set(false); focused.set(false)"
        (focus)="open.set(items().length > 0); focused.set(true)"
      />
      <ul id="county-results" role="listbox" aria-label="Counties found" [hidden]="!open()">
        @for (item of items(); track item.fips; let i = $index) {
          <!-- Options take no focus: the box keeps it, and arrow keys and Enter choose (WAI-ARIA combobox pattern). -->
          <!-- eslint-disable-next-line @angular-eslint/template/click-events-have-key-events, @angular-eslint/template/interactive-supports-focus -->
          <li
            role="option"
            [id]="'county-option-' + i"
            [attr.aria-selected]="i === active()"
            (mousedown)="$event.preventDefault()"
            (click)="choose(item)"
          >
            <span class="code">{{ item.cbsa }}</span>
            <span class="text"
              >{{ item.name }}, {{ item.state }}
              @if (item.cbsaName) {
                · {{ item.cbsaName }}
              }
            </span>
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
export class CountySearch {
  private readonly api = inject(Api);
  private readonly queries = new Subject<string>();

  /** The date of service: the crosswalk for its year is searched. */
  readonly date = input.required<string>();
  readonly disabled = input(false);
  readonly chosen = output<Schemas['CountyItem']>();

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
      return 'Search is unavailable. Enter the CBSA instead.';
    }
    return found.kind === 'done' && found.items.length === 0
      ? 'No counties match. Check the spelling, or enter the CBSA.'
      : null;
  });
  protected readonly status = computed(() => {
    const found = this.found();
    switch (found.kind) {
      case 'loading':
        return 'Searching…';
      case 'failed':
        return 'Search is unavailable. Enter the CBSA instead.';
      case 'done':
        return found.items.length === 0
          ? 'No counties match. Check the spelling, or enter the CBSA.'
          : `${String(found.items.length)} ${found.items.length === 1 ? 'county' : 'counties'} found.`;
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
            : this.api.searchCounties(q.trim(), this.date()).pipe(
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

  protected choose(item: Schemas['CountyItem']): void {
    this.chosen.emit(item);
    this.type('');
    this.open.set(false);
  }
}
