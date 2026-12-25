import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type LoadProgress, loadEnded, stillLoading } from '../core/setup-load';
import { systemName } from '../results/view';
import { today } from '../worksheet/model';
import { allFrom, pricedEarlier } from './price-years';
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

interface Reason {
  /** Beside the price list, in the folded list. */
  readonly why: string;
  /** After "Prices for <name>" or "<n> price lists": what happens to those left for this reason. */
  readonly then?: string;
  readonly link?: string;
  readonly path?: string;
}

/**
 * Why a service has no prices once the load has ended. The first three wait for an Admin, so each says what to do and
 * where; nobody has to do anything for the others.
 */
const reasons: Readonly<Record<string, Reason>> = {
  license: {
    why: 'Needs a license',
    then: 'need a license first.',
    link: 'Read and accept it',
    path: '/admin/licenses',
  },
  review: {
    why: 'A file is on hold',
    then: 'wait until you check a file.',
    link: 'Check it now',
    path: '/admin/releases',
  },
  paused: {
    why: 'Loading is paused',
    then: 'are paused in Settings.',
    link: 'Open Settings',
    path: '/admin/settings',
  },
  retrying: {
    why: 'Could not be loaded yet; trying again',
    then: 'could not be loaded yet. Breaking B tries again every hour.',
    link: 'See why',
    path: '/admin/releases',
  },
  unchecked: {
    why: 'Could not be checked yet; trying again',
    then: 'could not be checked yet. Breaking B tries again every hour.',
    link: 'Open Status',
    path: '/admin/status',
  },
  saving: { why: 'Being saved now', then: 'are being saved now.' },
  unpublished: { why: 'Not published by Medicare yet' },
};
/** Those only an Admin can end. */
const waits = ['license', 'review', 'paused'];

/** Why the year before loads too (42 CFR 424.44(a)(1)). */
const lateClaims = 'Medicare accepts a claim for up to one year after the service';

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
        <progress [value]="part()" max="100" [attr.aria-label]="loads()"></progress>
        <div class="part" [style.width.%]="part()"></div>
      </div>
    }
    @if (ended()) {
      @if (after()) {
        <p class="step">
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M12 4v11M7 10.5l5 5 5-5M5 20h14" />
          </svg>
          <span class="doing">Downloading and saving Medicare’s {{ earlier() }} files</span>
          <span class="count">{{ part() }}%</span>
        </p>
      }
      <div class="outcome">
        @for (line of outcome(); track $index) {
          <p>
            {{ line.text }}
            @if (line.path) {
              <a [routerLink]="line.path">{{ line.link }}</a>
            }
          </p>
        }
      </div>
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
        <p class="why">{{ why() }}</p>
      }
    }
    <!-- Folded, on one line of its own: above every screen, so it neither pushes the work down nor moves it as more is ready. -->
    @if (!compact() && systems().length > 0 && !ended()) {
      <details>
        <summary>{{ sum() }}</summary>
        <div class="services">
          <p class="why">{{ why() }}</p>
          @if (whole().length > 0) {
            <h3>You can price these now</h3>
            <ul>
              @for (s of whole(); track s.system) {
                <li class="ready">
                  <span>{{ s.name }}</span>
                  <app-status [kind]="s.kind">{{ s.when }}</app-status>
                </li>
              }
            </ul>
          }
          @if (rated().length > 0) {
            <h3>Rates are in; Medicare’s claim rules are still loading</h3>
            <p class="why">
              Every line shows its rate now. The rules say which codes can be billed together and
              how a hospital is paid, so a claim that needs them is priced once they are in.
            </p>
            <ul>
              @for (s of rated(); track s.system) {
                <li>
                  <span>{{ s.name }}</span>
                  <app-status [kind]="s.kind">{{ s.when }}</app-status>
                </li>
              }
            </ul>
          }
          @if (ready().length === 0) {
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
  /** This year, whose prices load first. */
  private readonly year = computed(() => String(this.progress()?.year ?? today().slice(0, 4)));
  /** The years before this one still to load, as said; empty when there are none. */
  protected readonly earlier = computed(() =>
    new Intl.ListFormat('en-US').format((this.progress()?.earlierYears ?? []).map(String).sort()),
  );
  /** Whether everything for this year is in and only the years before it still load. */
  protected readonly after = computed(
    () => this.ended() && this.missing().length === 0 && this.earlier() !== '',
  );
  protected readonly loads = computed(
    () => `${this.after() ? this.earlier() : this.year()} prices loaded`,
  );
  protected readonly why = computed(
    () =>
      `Breaking B is downloading Medicare’s official prices, checking each file and saving it for you. This happens once; later updates download automatically.${this.earlier() ? ` After ${this.year()} it loads ${this.earlier()}, because ${lateClaims}.` : ''}`,
  );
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
      return this.earlier()
        ? `Loading ${this.year()} prices, then ${this.earlier()}`
        : `Loading Medicare’s ${this.year()} prices`;
    }
    const ready = this.ready().length;
    return this.after()
      ? `${this.year()} prices are ready. Now loading ${this.earlier()}`
      : this.missing().length === 0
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
      : ready < all
        ? `${this.count()}.`
        : this.rated().length > 0
          ? 'All rates are in. Some claim rules are still loading.'
          : 'All Medicare price lists are ready to use.';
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
          kind: s.rulesLoading ? 'info' : state.kind,
          when: s.rulesLoading
            ? `Rates ready; rules ${minutes > 0 ? `in about ${String(minutes)} min` : 'still loading'}`
            : minutes > 0
              ? `Ready in about ${String(minutes)} min`
              : state.text,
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
  /**
   * What happens now that the load has ended, a sentence for each reason, so they add up to the price lists that are not
   * ready: what waits for an Admin first. During setup the next step comes before them, and nothing links away.
   */
  protected readonly outcome = computed((): { text: string; link?: string; path?: string }[] => {
    const missing = this.missing();
    const groups = Object.keys(reasons)
      .map((reason) => ({ reason, names: missing.filter((s) => s.reason === reason) }))
      .filter((g) => g.names.length > 0);
    const checks = groups.filter((g) => g.reason === 'review' || g.reason === 'paused').at(-1);
    const lines = groups.map(({ reason, names }) => {
      const one = names.length === 1;
      const others = groups.length === 1 && this.ready().length > 0 ? 'the other ' : '';
      const who = one
        ? `prices for ${names[0].name}`
        : `${others}${String(names.length)} price lists`;
      if (reason === 'unpublished') {
        return { text: `Medicare has not published ${who} yet.` };
      }
      const { then, link, path } = reasons[reason];
      const text = `${who[0].toUpperCase()}${who.slice(1)} `;
      if (!this.compact()) {
        return { text: text + (then ?? ''), link, path };
      }
      // Nothing links away during setup, so it says when the way there opens.
      const after = reason === checks?.reason ? ' After setup, Breaking B shows you where.' : '';
      return {
        text:
          reason === 'license'
            ? `${text}load once ${one ? 'their license is' : 'their licenses are'} accepted.`
            : text + (then ?? '') + after,
      };
    });
    const alone = missing.every((s) => !waits.includes(s.reason));
    const years = this.earlier();
    const earlier = years
      ? `Medicare’s ${years} prices are loading now: ${String(Number(this.progress()?.earlierPercent ?? 0))}% are in.`
      : '';
    if (this.compact()) {
      const tells =
        alone && missing.length > 0
          ? 'A message at the top of the page tells you when they are ready to use.'
          : '';
      return [
        { text: this.next() },
        ...[[...lines.map((l) => l.text), tells].filter(Boolean).join(' '), earlier]
          .filter(Boolean)
          .map((text) => ({ text })),
      ];
    }
    if (missing.length === 0) {
      return [
        {
          text: years
            ? `You can price ${this.year()} claims now. Breaking B loads ${years} too, because ${lateClaims}; you can price those claims when this reaches 100%.${Number(this.progress()?.earlierYears[0]) < allFrom ? ` ${pricedEarlier}` : ''}`
            : 'You can price claims now. New files from Medicare download automatically.',
        },
      ];
    }
    return [
      ...lines,
      ...(alone
        ? [
            {
              text: 'You do not need to do anything: this page tells you when they are ready to use.',
            },
          ]
        : []),
      ...(earlier ? [{ text: earlier }] : []),
    ];
  });
  protected readonly ready = computed(() => this.systems().filter((s) => s.state === 'ready'));
  /** Those whose claims have every rule and edit too, and those with only their rates in: a claim may wait (ENG-14). */
  protected readonly whole = computed(() => this.ready().filter((s) => !s.rulesLoading));
  protected readonly rated = computed(() => this.ready().filter((s) => s.rulesLoading));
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
    const say = (what: string, systems: readonly { name: string }[]) =>
      systems.length > 0 ? `${what}: ${systems.map((s) => s.name).join(', ')}.` : '';
    return [say('Ready to price', this.whole()), say('Rates ready', this.rated())]
      .filter(Boolean)
      .join(' ');
  });
}
