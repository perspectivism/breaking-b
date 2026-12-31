import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  type Observable,
  Subject,
  catchError,
  concat,
  debounceTime,
  map,
  of,
  switchMap,
  takeUntil,
  timer,
} from 'rxjs';
import { Api, type Schemas } from '../api/api';
import { Patience } from '../api/patience';
import { DescriptionPreference } from '../core/descriptions';
import { Sparkles } from '../shared/sparkles';

/** Why nothing was found: while files still load, that a code is not in yet, never that there is none (ENG-14). */
function noMatch(early: boolean): string {
  return early
    ? 'Not found yet: Medicare’s code lists are still loading. Try again in a few minutes, or enter the code in a line.'
    : 'No codes match. Check the spelling, or enter the code in a line.';
}

function codes(count: number): string {
  return `${String(count)} ${count === 1 ? 'code' : 'codes'}`;
}

/** How long a search takes before the ring shows, and before words say that it goes on, in milliseconds. */
const slowAfter = 400;
const longAfter = 2000;

/** How long after what has the words shows, with nothing more typed, matches by meaning are asked for (SRCH-02). */
const meaningAfter = 300;

type Listed = Extract<Found, { kind: 'done' }>;

type Found =
  | { readonly kind: 'idle' }
  /** With the list before this search, which stands until its answer. */
  | { readonly kind: 'loading'; readonly before: Listed | null }
  | {
      readonly kind: 'done';
      readonly items: readonly Schemas['SearchItem'][];
      /** The releases that would load the date's codes, when this caller may load them (SRCH-02). */
      readonly load: readonly string[];
      /** Whether more matched than the list holds. */
      readonly more: boolean;
      /** Files that list codes are still loading, so one not found may only not be in yet (ENG-14). */
      readonly early: boolean;
      /** Matches by meaning are still to come, after these. */
      readonly coming: boolean;
    }
  | { readonly kind: 'failed' };

function done(r: Schemas['SearchResponse']): Found {
  return {
    kind: 'done',
    items: r.items,
    load: r.load ?? [],
    more: r.more,
    early: r.stillLoading === true,
    coming: r.meaningLater === true,
  };
}

/** A code close in meaning or in spelling, which does not have the words typed. */
function isClose(item: Schemas['SearchItem'] | undefined): boolean {
  return item?.matched === 'meaning' || item?.matched === 'similar';
}

/**
 * Search by code or words as the user types (DSN-03, SRCH-02), as a combobox with a list of results: each
 * shows its primary description and, when another one matched, that one (DESC-01, DESC-03).
 */
@Component({
  selector: 'app-code-search',
  imports: [Sparkles],
  styleUrl: './code-search.scss',
  template: `
    <label for="code-search" class="visually-hidden">Search for a code or a service</label>
    <div class="combo">
      <svg viewBox="0 0 24 24" aria-hidden="true" [class.turning]="turns()">
        @if (!turns()) {
          <circle cx="11" cy="11" r="7" />
          <path d="m20 20-4-4" />
        } @else {
          <circle class="track" cx="12" cy="12" r="9" />
          <path d="M12 3a9 9 0 0 1 9 9" />
        }
      </svg>
      <input
        #box
        id="code-search"
        type="search"
        role="combobox"
        autocomplete="off"
        spellcheck="false"
        aria-autocomplete="list"
        aria-controls="code-results"
        [placeholder]="showsAdded() && added() ? added() : 'Search for a code or a service'"
        aria-keyshortcuts="/"
        [attr.aria-expanded]="open()"
        [attr.aria-activedescendant]="active() >= 0 ? 'code-option-' + active() : null"
        [value]="query()"
        (input)="type(box.value)"
        (keydown)="key($event)"
        (blur)="open.set(false); focused.set(false); showsAdded.set(false)"
        (focus)="enter()"
        (click)="open.set(count() > 0)"
      />
      <ul
        id="code-results"
        role="listbox"
        aria-label="Codes found"
        [hidden]="!open() || count() === 0"
        [class.stale]="stale() && lag() === 'slow'"
      >
        @for (item of items(); track item.code; let i = $index) {
          @if (heading(i); as group) {
            <!-- Each option says its group too, since a listbox's options are all that is read out. -->
            <li role="presentation" class="group">Medicare group: {{ group }}</li>
          }
          @if (i === firstClose()) {
            <li role="presentation" class="group close">
              Close matches
              @if (waitsBelow()) {
                <span class="waiting long">
                  <span class="spinner" aria-hidden="true"></span><span>Still searching…</span>
                </span>
              }
            </li>
          }
          <!-- Options take no focus: the box keeps it, and arrow keys and Enter choose (WAI-ARIA combobox pattern). -->
          <!-- eslint-disable-next-line @angular-eslint/template/click-events-have-key-events, @angular-eslint/template/interactive-supports-focus -->
          <li
            role="option"
            [id]="'code-option-' + i"
            [attr.aria-selected]="i === active()"
            (mousedown)="$event.preventDefault()"
            (click)="choose(item)"
          >
            <span class="code">{{ item.code }}</span>
            <span class="text">{{ descriptions.primary(item) }}</span>
            @if (item.medicareGroup; as group) {
              <span class="visually-hidden">Medicare group: {{ group }}</span>
            }
            @if (i >= firstClose()) {
              <span class="visually-hidden">Close match</span>
            }
            @if (item.matchedDescription; as matched) {
              <span class="matched">matched: “{{ matched }}”</span>
            }
            @if (item.notPricedByMedicare) {
              <span class="not-priced">Not priced by Medicare</span>
            }
          </li>
        }
        @if (waitsBelow() && firstClose() === items().length) {
          <li role="presentation" class="group close">
            Close matches
            <span class="waiting long">
              <span class="spinner" aria-hidden="true"></span><span>Still searching…</span>
            </span>
          </li>
        }
        @if (more()) {
          <li role="presentation" class="more">{{ moreText() }}</li>
        }
        @if (load().length > 0) {
          <!-- eslint-disable-next-line @angular-eslint/template/click-events-have-key-events, @angular-eslint/template/interactive-supports-focus -->
          <li
            role="option"
            class="load"
            [id]="'code-option-' + loadIndex()"
            [attr.aria-selected]="active() === loadIndex()"
            (mousedown)="$event.preventDefault()"
            (click)="loadData()"
          >
            Load data for {{ date() }}
          </li>
        }
        @if (offersLookup()) {
          <!-- eslint-disable-next-line @angular-eslint/template/click-events-have-key-events, @angular-eslint/template/interactive-supports-focus -->
          <li
            role="option"
            class="lookup"
            [id]="'code-option-' + lookupIndex()"
            [attr.aria-selected]="active() === lookupIndex()"
            (mousedown)="$event.preventDefault()"
            (click)="lookUp()"
          >
            <app-sparkles />
            <span>Not listed? <strong>Find the code with AI</strong></span>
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
export class CodeSearch {
  private readonly api = inject(Api);
  private readonly injector = inject(Injector);
  private readonly patience = inject(Patience);
  protected readonly descriptions = inject(DescriptionPreference);
  private readonly box = viewChild.required<ElementRef<HTMLInputElement>>('box');
  private readonly queries = new Subject<string>();

  /** The date to search as of: codes not in effect then are left out. */
  readonly date = input.required<string>();
  /** Whether web lookup is on, so the last row offers Find the code with AI (AI-04). */
  readonly webLookup = input(false);
  readonly chosen = output<Schemas['SearchItem']>();
  /**
   * What choosing a code added, shown in the empty field until the next search or leaving it, since the line may be out
   * of view; in the field, it covers nothing.
   */
  readonly added = input('');
  /** What the load asked for here says, shown under the box: at phone widths the estimate that also says it is out of view. */
  readonly loadSays = input('');
  private readonly loadAsked = signal(false);
  protected readonly showsAdded = signal(false);
  /** Find the code with AI was chosen: the phrase and the local matches, whose descriptions it keeps (AI-04). */
  readonly lookupRequested = output<{
    readonly phrase: string;
    readonly items: readonly Schemas['SearchItem'][];
  }>();
  /** Load data for the date was chosen: the releases to load (SRCH-02, ING-23). */
  readonly loadRequested = output<readonly string[]>();

  protected readonly query = signal('');
  protected readonly found = signal<Found>({ kind: 'idle' });
  private readonly coming = computed(() => {
    const found = this.found();
    return found.kind === 'done' && found.coming;
  });
  private readonly searching = computed(() => this.found().kind === 'loading' || this.coming());
  /** What the wait shows: nothing for a quick answer, which would only flash; then the ring; then words too. */
  protected readonly wait = signal<'none' | 'slow' | 'long'>('none');
  /** The ring is in the box until this search lists something, then beside Close matches, which are what is still to come. */
  protected readonly turns = computed(
    () =>
      this.wait() !== 'none' && !this.waitsBelow() && (this.stale() || this.items().length === 0),
  );
  protected readonly waitsBelow = computed(
    () => this.wait() !== 'none' && this.listed()?.coming === true && this.items().length > 0,
  );
  /** How long the list from before has stood since the last letter: dimmed when slow, gone when long. */
  protected readonly lag = signal<'none' | 'slow' | 'long'>('none');
  protected readonly open = signal(false);
  private lookingUp = false;
  protected readonly active = signal(-1);
  /**
   * What the drop-down lists. The last answer stands until the next one, so typing on does not empty and fill the list at
   * each letter (DSN-03); an answer that takes long is waited for without it, as it is to other words.
   */
  private readonly listed = computed<Listed | null>(() => {
    const found = this.found();
    return found.kind === 'done'
      ? found
      : found.kind === 'loading' && this.lag() !== 'long'
        ? found.before
        : null;
  });
  /** The list shown is still the one before. */
  protected readonly stale = computed(() => this.found().kind === 'loading' && !!this.listed());
  protected readonly items = computed(() => this.listed()?.items ?? []);
  /** The Medicare group's name above the first of its codes, for codes found by it (SRCH-01). */
  protected heading(index: number): string | null {
    const group = this.items()[index].medicareGroup ?? null;
    return index > 0 && group === this.items()[index - 1].medicareGroup ? null : group;
  }

  /** Where the close matches start, which come last; the list's length when it has none. */
  protected readonly firstClose = computed(() => {
    const at = this.items().findIndex(isClose);
    return at < 0 ? this.items().length : at;
  });

  protected readonly more = computed(() => this.listed()?.more === true);
  /** Says that the list was cut, and what brings the rest (SRCH-02). */
  protected readonly moreText = computed(
    () =>
      `These are the ${String(this.items().length)} best matches. Add a word to narrow the search.`,
  );
  protected readonly load = computed(() => this.listed()?.load ?? []);
  /** Find the code with AI, after the local matches, once a search has finished (AI-04). */
  protected readonly offersLookup = computed(() => {
    const listed = this.listed();
    return (
      this.webLookup() &&
      this.query().trim() !== '' &&
      (listed ? !listed.coming : this.found().kind === 'failed')
    );
  });
  protected readonly loadIndex = computed(() => this.items().length);
  protected readonly lookupIndex = computed(
    () => this.items().length + (this.load().length > 0 ? 1 : 0),
  );
  /** Options in the list: the codes, Load data for the date, then Find the code with AI last (SRCH-02), when offered. */
  protected readonly count = computed(
    () => this.items().length + (this.offersLookup() ? 1 : 0) + (this.load().length > 0 ? 1 : 0),
  );
  /** Shown in the drop-down when there is nothing to choose, or a load was asked for there. */
  protected readonly message = computed(() => {
    const found = this.found();
    if (!this.focused()) {
      return null;
    }
    if (this.loadAsked() && found.kind === 'idle' && this.loadSays() !== '') {
      return this.loadSays();
    }
    if (found.kind === 'failed') {
      return 'Search is unavailable. Enter the code in a line instead.';
    }
    if (found.kind === 'loading' || (this.coming() && this.items().length === 0)) {
      return this.wait() !== 'long' || this.listed()?.items.length
        ? null
        : this.patience.starting()
          ? 'Searching… Breaking B is still starting.'
          : 'Still searching…';
    }
    return found.kind === 'done' && this.count() === 0 ? noMatch(found.early) : null;
  });
  protected readonly focused = signal(false);
  protected readonly status = computed(() => {
    const found = this.found();
    switch (found.kind) {
      case 'loading':
        return 'Searching…';
      case 'failed':
        return 'Search is unavailable. Enter the code in a line instead.';
      case 'done':
        if (found.coming) {
          return found.items.length === 0
            ? 'Searching…'
            : `${codes(found.items.length)} so far. Still searching for close matches.`;
        }
        if (found.items.length === 0 && found.load.length > 0) {
          return `No codes are loaded for ${this.date()}. Load data for ${this.date()} is in the list.`;
        }
        return found.items.length === 0
          ? noMatch(found.early)
          : found.more
            ? this.moreText()
            : `${codes(found.items.length)} found.`;
      default:
        return '';
    }
  });

  constructor() {
    // Typing on while it searches starts no new wait, so the ring does not come and go.
    effect((cleanup) => {
      if (!this.searching()) {
        this.wait.set('none');
        return;
      }
      const slow = setTimeout(() => {
        this.wait.set('slow');
      }, slowAfter);
      const long = setTimeout(() => {
        this.wait.set('long');
      }, longAfter);
      cleanup(() => {
        clearTimeout(slow);
        clearTimeout(long);
      });
    });
    effect((cleanup) => {
      this.query();
      this.lag.set('none');
      if (this.found().kind !== 'loading') {
        return;
      }
      const slow = setTimeout(() => {
        this.lag.set('slow');
      }, slowAfter);
      const long = setTimeout(() => {
        this.lag.set('long');
      }, longAfter);
      cleanup(() => {
        clearTimeout(slow);
        clearTimeout(long);
      });
    });
    this.queries
      .pipe(
        debounceTime(150),
        switchMap((q) =>
          (q.trim() === '' ? of<Found>({ kind: 'idle' }) : this.search(q.trim())).pipe(
            map((found) => ({ q, found })),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe(({ q, found }) => {
        // Typed on, or a code chosen, before the answer: it is to something no longer in the box.
        if (q !== this.query()) {
          return;
        }
        // The rest of a list that shows: what was reached or closed in it stays so.
        const rest = this.coming() && this.items().length > 0;
        if (
          found.kind === 'done' &&
          found.coming &&
          this.found().kind === 'loading' &&
          found.items.length + found.load.length === 0
        ) {
          // Nothing has the words, and what is close is still to come: that is the answer to wait for.
          return;
        }

        this.found.set(found);
        if (!rest) {
          this.active.set(-1);
          this.open.set(this.focused() && found.kind === 'done' && this.count() > 0);
        }
      });
  }

  /** What matches by words at once, then all of it when matches by meaning are to come: words alone when those fail. */
  private search(q: string): Observable<Found> {
    const date = this.date();
    return this.api.searchCodesInSteps(q, date, 'first').pipe(
      switchMap((first) =>
        first.meaningLater !== true
          ? of(done(first))
          : concat(
              of(done(first)),
              // Asked once typing rests, so a word is not sent to Foundry a letter at a time.
              timer(meaningAfter).pipe(
                takeUntil(this.queries),
                switchMap(() => this.api.searchCodesInSteps(q, date, 'all')),
                map(done),
                catchError(() =>
                  of<Found>(
                    first.items.length > 0
                      ? done({ ...first, meaningLater: false })
                      : { kind: 'failed' },
                  ),
                ),
              ),
            ),
      ),
      catchError(() => of<Found>({ kind: 'failed' })),
    );
  }

  focus(): void {
    this.box().nativeElement.focus();
  }

  /** Empties the field once a code the lookup found was added, and shows what that added, as choosing one here does. */
  clear(): void {
    this.type('');
    this.open.set(false);
    this.showsAdded.set(true);
  }

  protected enter(): void {
    // Its dialog gives focus back when it closes: the list it was opened from stays shut then.
    this.open.set(this.count() > 0 && !this.lookingUp);
    this.lookingUp = false;
    this.focused.set(true);
  }

  protected type(text: string): void {
    this.showsAdded.set(false);
    this.loadAsked.set(false);
    this.query.set(text);
    const listed = this.listed();
    this.active.set(-1);
    this.found.set(text.trim() === '' ? { kind: 'idle' } : { kind: 'loading', before: listed });
    this.queries.next(text);
  }

  protected key(event: KeyboardEvent): void {
    const count = this.count();
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        this.open.set(count > 0);
        this.active.set(count === 0 ? -1 : (this.active() + 1) % count);
        this.showActive();
        break;
      case 'ArrowUp':
        event.preventDefault();
        this.open.set(count > 0);
        // From the box itself, Up goes to the last one.
        this.active.set(this.active() <= 0 ? count - 1 : this.active() - 1);
        this.showActive();
        break;
      case 'Enter':
        if (this.open() && this.active() >= 0) {
          event.preventDefault();
          if (this.active() < this.items().length) {
            this.choose(this.items()[this.active()]);
          } else if (this.load().length > 0 && this.active() === this.loadIndex()) {
            this.loadData();
          } else {
            this.lookUp();
          }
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

  /** Scrolls the list, and the page where the list runs past it, so what Enter would choose is in view. */
  private showActive(): void {
    const id = `code-option-${String(this.active())}`;
    afterNextRender(
      () => {
        const option = document.getElementById(id);
        const list = option?.closest('[role=listbox]');
        if (option && list && option.offsetHeight > list.clientHeight) {
          // Taller than the list, as on a phone: its code first, not the end of its description.
          list.scrollTop +=
            option.getBoundingClientRect().top - list.getBoundingClientRect().top - list.clientTop;
          list.scrollIntoView({ block: 'nearest' });
        } else {
          option?.scrollIntoView({ block: 'nearest' });
        }
      },
      { injector: this.injector },
    );
  }

  protected lookUp(): void {
    this.lookingUp = true;
    this.lookupRequested.emit({
      phrase: this.query().trim(),
      items: this.stale() ? [] : this.items(),
    });
    this.open.set(false);
  }

  protected loadData(): void {
    this.loadRequested.emit(this.load());
    this.type('');
    this.loadAsked.set(true);
    this.open.set(false);
  }

  protected choose(item: Schemas['SearchItem']): void {
    this.chosen.emit(item);
    this.clear();
  }
}
