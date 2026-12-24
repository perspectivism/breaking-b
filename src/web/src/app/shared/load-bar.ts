import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type LoadProgress, loadEnded, stillLoading } from '../core/setup-load';
import { systemName } from '../results/view';
import { Status, type StatusKind } from './status';

const states: Readonly<Record<string, { readonly kind: StatusKind; readonly text: string }>> = {
  ready: { kind: 'neutral', text: 'Ready to price' },
  loading: { kind: 'info', text: 'Loading now' },
  waiting: { kind: 'muted', text: 'Up next' },
  missing: { kind: 'caution', text: 'Not loaded' },
};
const order = ['ready', 'loading', 'waiting', 'missing'];
/** Ready first and those not coming last; between them the soonest first. */
const late = (state: string): number => (state === 'ready' ? 0 : state === 'missing' ? 2 : 1);

/**
 * Why a service has no prices once the load has ended. The first three wait for an Admin, so each says what to do and
 * where; the others come by themselves.
 */
const reasons: Readonly<
  Record<
    string,
    {
      readonly why: string;
      readonly one?: string;
      readonly many?: string;
      readonly link?: string;
      readonly path?: string;
    }
  >
> = {
  license: {
    why: 'Needs a license',
    one: 'needs a license first.',
    many: 'need a license first.',
    link: 'Read and accept it',
    path: '/admin/licenses',
  },
  review: {
    why: 'A file is on hold',
    one: 'waits until you check a file.',
    many: 'wait until you check a file.',
    link: 'Check it now',
    path: '/admin/releases',
  },
  paused: {
    why: 'Loading is paused',
    one: 'is paused in Settings.',
    many: 'are paused in Settings.',
    link: 'Open Settings',
    path: '/admin/settings',
  },
  retrying: { why: 'Could not be loaded; trying again' },
  saving: { why: 'Being saved now' },
  unpublished: { why: 'Not published by Medicare yet' },
};

/** The time left in whole minutes: seconds would jump as files of very different sizes come in. */
export function timeLeft(minutes: number | null): string {
  if (minutes === null) {
    return 'Working out the time left…';
  }
  return minutes <= 1 ? 'About a minute left' : `About ${String(minutes)} minutes left`;
}

/**
 * How far the load of Medicare's files is, for someone who has never seen it (ADM-10): what is happening and why, the time
 * left, the step it is on, and which of Medicare's price lists can be used already.
 */
@Component({
  selector: 'app-load-bar',
  imports: [RouterLink, Status],
  styleUrl: './load-bar.scss',
  template: `
    <div class="top" [class.ended]="ended()">
      <h2>{{ heading() }}</h2>
      @if (!ended()) {
        <span class="left">{{ left() }}</span>
      }
      <!-- The button that puts it away, once nothing is left to follow. -->
      <ng-content />
    </div>
    @if (busy()) {
      <div class="track">
        <progress [value]="part()" max="100" aria-label="Medicare’s prices loaded"></progress>
        <div class="part" [style.width.%]="part()"></div>
      </div>
    }
    @if (ended()) {
      <p>
        {{ outcome().text }}
        @if (outcome().path) {
          <a class="follow" [routerLink]="outcome().path">{{ outcome().link }}</a>
        }
      </p>
      @if (missing().length > 0) {
        <details>
          <summary>Which ones, and why</summary>
          <ul>
            @for (s of missing(); track s.system) {
              <li>
                <span>{{ s.name }}</span>
                <app-status [kind]="s.kind">{{ s.why }}</app-status>
              </li>
            }
          </ul>
        </details>
      }
    } @else {
      <!-- Always the same lines, so nothing below moves as they change. -->
      <p class="step">
        <svg viewBox="0 0 24 24" aria-hidden="true">
          @if (progress()?.saving) {
            <ellipse cx="12" cy="6" rx="7" ry="3" />
            <path d="M5 6v12c0 1.7 3.1 3 7 3s7-1.3 7-3V6M5 12c0 1.7 3.1 3 7 3s7-1.3 7-3" />
          } @else {
            <path d="M12 4v11M7 10.5l5 5 5-5M5 20h14" />
          }
        </svg>
        <span class="doing">{{ step() }}</span>
        <span class="count">{{ percent() }}%</span>
      </p>
      @if (compact()) {
        <p class="why">{{ why }}</p>
      }
    }
    <!-- Folded, on one line of its own: above every screen, so it neither pushes the work down nor moves it as more is ready. -->
    @if (!compact() && systems().length > 0 && !ended()) {
      <details>
        <summary>{{ sum() }}</summary>
        <div class="services">
          <p class="why">{{ why }}</p>
          @if (ready().length > 0) {
            <h3>You can price these now</h3>
            <ul>
              @for (s of ready(); track s.system) {
                <li class="ready">
                  <span>{{ s.name }}</span>
                  <app-status [kind]="s.kind">{{ s.when }}</app-status>
                </li>
              }
            </ul>
          } @else {
            <h3>Nothing can be priced yet</h3>
            <p>{{ first() }}</p>
          }
          @if (later().length > 0) {
            <h3>Available soon: still downloading or being saved</h3>
            <ul>
              @for (s of later(); track s.system) {
                <li>
                  <span>{{ s.name }}</span>
                  <app-status [kind]="s.kind">{{ s.when }}</app-status>
                </li>
              }
            </ul>
            <p class="why">
              You can enter your whole claim now: every line shows its rate as soon as it is ready.
            </p>
          }
        </div>
      </details>
    }
    <!-- Said once per step for screen readers, not at every percent. -->
    <p class="visually-hidden" role="status">{{ said() }}</p>
  `,
})
export class LoadBar {
  readonly progress = input<LoadProgress | null>(null);
  protected readonly why =
    'Breaking B is downloading Medicare’s official prices, checking each file and saving it for you. This happens once; later updates download automatically.';
  /**
   * During setup, what to do on that page. It comes first once the load has ended, since nobody needs to wait for the
   * rest, and the list of services is left out.
   */
  readonly next = input('');
  protected readonly compact = computed(() => this.next() !== '');
  protected readonly percent = computed(() => Number(this.progress()?.percent ?? 0));
  protected readonly ended = computed(() => {
    const progress = this.progress();
    return progress !== null && loadEnded(progress);
  });
  protected readonly busy = computed(() => {
    const progress = this.progress();
    return progress === null || stillLoading(progress);
  });
  /** How full the bar is: of the load, then of the services that can be priced, then of the earlier years' files. */
  protected readonly part = computed(() => {
    if (!this.ended()) {
      return this.percent();
    }
    return this.missing().length > 0
      ? Math.round((100 * this.ready().length) / this.systems().length)
      : Number(this.progress()?.earlierPercent ?? 100);
  });
  protected readonly heading = computed(() => {
    if (!this.ended()) {
      return 'Getting Medicare’s prices ready';
    }
    const ready = this.ready().length;
    return this.missing().length === 0
      ? 'Medicare’s prices are ready to use'
      : ready === 0
        ? 'No prices are ready to use yet'
        : this.count();
  });
  /** What can be priced, in the one line that is always seen. */
  protected readonly sum = computed(() => {
    const [ready, all] = [this.ready().length, this.systems().length];
    return ready === 0
      ? `No prices are ready yet. ${this.first(true)}`
      : ready === all
        ? 'All Medicare price lists are ready to use.'
        : `${this.count()}.`;
  });
  /** One price list for each kind of service, named as what a person sees downloading. */
  private count(): string {
    const [ready, all] = [this.ready().length, this.systems().length];
    return `${String(ready)} of ${String(all)} Medicare price lists ${ready === 1 ? 'is' : 'are'} ready to use`;
  }
  protected readonly left = computed(() => {
    const minutes = this.progress()?.minutesLeft ?? null;
    return timeLeft(minutes === null ? null : Number(minutes));
  });
  protected readonly step = computed(() => {
    const progress = this.progress();
    if (!progress?.checking) {
      return 'Connecting to Medicare’s website…';
    }
    return progress.current
      ? `${progress.saving ? 'Saving to the database' : 'Downloading'}: ${progress.current}`
      : progress.saving
        ? 'Saving to the database…'
        : 'Checking for the next files…';
  });
  protected readonly systems = computed(() =>
    (this.progress()?.systems ?? [])
      .map((s) => {
        const state = states[s.state] ?? states['waiting'];
        const minutes = s.minutesLeft === null ? 0 : Number(s.minutesLeft);
        return {
          ...s,
          ...state,
          name: systemName(s.system),
          minutes,
          when: minutes > 0 ? `Ready in about ${String(minutes)} min` : state.text,
        };
      })
      .sort(
        (a, b) =>
          late(a.state) - late(b.state) ||
          a.minutes - b.minutes ||
          order.indexOf(a.state) - order.indexOf(b.state) ||
          a.name.localeCompare(b.name),
      ),
  );
  /** Those without prices once the load has ended, what waits for an Admin first, each with why. */
  protected readonly missing = computed(() => {
    const known = Object.keys(reasons);
    return this.systems()
      .filter((s) => s.state === 'missing')
      .map((s) => {
        const reason = s.reason !== null && known.includes(s.reason) ? s.reason : 'retrying';
        return { ...s, reason, why: reasons[reason].why };
      })
      .sort((a, b) => known.indexOf(a.reason) - known.indexOf(b.reason));
  });
  /** What to do once the load has ended, in one line: the first thing that waits for an Admin, or that nothing does. */
  protected readonly outcome = computed((): { text: string; link?: string; path?: string } => {
    const missing = this.missing();
    if (this.compact()) {
      return { text: [this.next(), this.rest()].join(' ').trim() };
    }
    if (missing.length === 0) {
      const years = new Intl.ListFormat('en-US').format(
        (this.progress()?.earlierYears ?? []).map(String).sort(),
      );
      return {
        text: years
          ? `You can price claims now. Medicare’s files for ${years} are still loading in the background.`
          : 'You can price claims now. New files from Medicare download automatically.',
      };
    }
    const says = reasons[missing[0].reason];
    const names = missing.filter((s) => says.path === undefined || s.reason === missing[0].reason);
    const one = names.length === 1;
    const who = one ? names[0].name : `${String(names.length)} price lists`;
    return says.path === undefined
      ? {
          text: `${this.background()}. You do not need to do anything: this page tells you when they are ready to use.`,
        }
      : { text: `${who} ${(one ? says.one : says.many) ?? ''}`, link: says.link, path: says.path };
  });
  /** After the next step of setup: what happens to the services without prices, and who says when they have them. */
  private rest(): string {
    const missing = this.missing();
    if (missing.length === 0) {
      return '';
    }
    const reason = missing[0].reason;
    const waits = reasons[reason].path !== undefined;
    const names = missing.filter((s) => !waits || s.reason === reason);
    const one = names.length === 1;
    const who = one ? names[0].name : `${String(names.length)} price lists`;
    if (reason === 'license') {
      return `${who} ${one ? 'loads once its license is' : 'load once their licenses are'} accepted.`;
    }
    return waits
      ? `Breaking B then shows what ${who} still ${one ? 'needs' : 'need'}.`
      : `${this.background()}, and a message at the top of the page tells you when they are ready to use.`;
  }
  /** What happens to the prices nobody has to do anything for: downloading, being processed or not published yet. */
  private background(): string {
    const missing = this.missing();
    const count = (reason: string) => missing.filter((s) => s.reason === reason).length;
    const who =
      missing.length === 1
        ? `prices for ${missing[0].name}`
        : `${this.ready().length > 0 ? 'the other ' : ''}${String(missing.length)} price lists`;
    const later = count('unpublished');
    if (later === missing.length) {
      return `Medicare has not published ${who} yet`;
    }
    const doing =
      count('saving') === missing.length
        ? 'being processed in the background'
        : 'still downloading in the background';
    return `${who[0].toUpperCase()}${who.slice(1)} are ${doing}${later > 0 ? ' or not published by Medicare yet' : ''}`;
  }
  protected readonly ready = computed(() => this.systems().filter((s) => s.state === 'ready'));
  protected readonly later = computed(() => this.systems().filter((s) => s.state !== 'ready'));
  /** When the first of them opens. */
  protected first(short = false): string {
    const soonest = Math.min(...this.later().map((s) => s.minutes || Infinity));
    if (!Number.isFinite(soonest)) {
      return short ? 'The first are downloading.' : 'The first prices are downloading.';
    }
    const time = soonest === 1 ? 'a minute' : `${String(soonest)} minutes`;
    return short
      ? `The first are ready in about ${time}.`
      : `The first prices are ready to use in about ${time}.`;
  }
  protected readonly said = computed(() => {
    if (this.ended()) {
      return `${this.heading()}.`;
    }
    const ready = this.ready();
    return ready.length > 0 ? `Ready to price: ${ready.map((s) => s.name).join(', ')}.` : '';
  });
}
