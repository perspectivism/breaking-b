import { Component, computed, input } from '@angular/core';
import { type LoadProgress, loadEnded } from '../core/setup-load';
import { systemName } from '../results/view';
import { Status, type StatusKind } from './status';

const states: Readonly<Record<string, { readonly kind: StatusKind; readonly text: string }>> = {
  ready: { kind: 'neutral', text: 'Ready to price' },
  loading: { kind: 'info', text: 'Loading now' },
  waiting: { kind: 'muted', text: 'Up next' },
  missing: { kind: 'caution', text: 'Not loaded' },
};
const order = ['ready', 'loading', 'waiting', 'missing'];

/** The time left in whole minutes: seconds would jump as files of very different sizes come in. */
export function timeLeft(minutes: number | null): string {
  if (minutes === null) {
    return 'Working out the time left…';
  }
  return minutes <= 1 ? 'About a minute left' : `About ${String(minutes)} minutes left`;
}

/**
 * How far the load of Medicare's files is, for someone who has never seen it (ADM-10): what is happening and why, the time
 * left, the step it is on, and which kinds of service can be priced already.
 */
@Component({
  selector: 'app-load-bar',
  imports: [Status],
  styleUrl: './load-bar.scss',
  template: `
    <div class="top">
      <h2>{{ ended() ? 'Medicare’s prices are ready' : 'Getting Medicare’s prices ready' }}</h2>
      @if (!ended()) {
        <span class="left">{{ left() }}</span>
      }
    </div>
    @if (ended()) {
      <p>
        {{
          missing().length > 0
            ? 'The load has ended. ' +
              missing().join(', ') +
              ' cannot be priced for today yet: a file it needs is not in use.'
            : 'You can price claims now. New files from Medicare come in by themselves.'
        }}
      </p>
    } @else {
      <div class="track">
        <progress [value]="percent()" max="100" aria-label="Medicare’s prices loaded"></progress>
        <div class="part" [style.width.%]="percent()"></div>
      </div>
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
        <span>{{ step() }}</span>
        <span class="count">{{ percent() }}%</span>
      </p>
      <p class="why">
        Breaking B is bringing in Medicare’s official prices, checking each file and saving it for
        you. This happens once; later updates come in by themselves.
      </p>
    }
    @if (!compact() && systems().length > 0 && !ended()) {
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
          Each one becomes available by itself. You can enter your whole claim now: every line shows
          its rate as soon as it is ready.
        </p>
      }
    }
    <!-- Said once per step for screen readers, not at every percent. -->
    <p class="visually-hidden" role="status">{{ said() }}</p>
  `,
})
export class LoadBar {
  readonly progress = input<LoadProgress | null>(null);
  /** Without the list of services, where the page has other things to do first, as setup has. */
  readonly compact = input(false);
  protected readonly percent = computed(() => Number(this.progress()?.percent ?? 0));
  protected readonly ended = computed(() => {
    const progress = this.progress();
    return progress !== null && loadEnded(progress);
  });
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
          order.indexOf(a.state) - order.indexOf(b.state) ||
          a.minutes - b.minutes ||
          a.name.localeCompare(b.name),
      ),
  );
  /** Those whose file for today was held or could not be loaded. */
  protected readonly missing = computed(() =>
    this.systems()
      .filter((s) => s.state === 'missing')
      .map((s) => s.name),
  );
  protected readonly ready = computed(() => this.systems().filter((s) => s.state === 'ready'));
  protected readonly later = computed(() => this.systems().filter((s) => s.state !== 'ready'));
  /** When the first of them opens. */
  protected readonly first = computed(() => {
    const soonest = Math.min(...this.later().map((s) => s.minutes || Infinity));
    return Number.isFinite(soonest)
      ? `The first prices are ready in about ${soonest === 1 ? 'a minute' : `${String(soonest)} minutes`}.`
      : 'The first prices are on their way.';
  });
  protected readonly said = computed(() => {
    if (this.ended()) {
      return 'Medicare’s prices are ready.';
    }
    const ready = this.ready();
    return ready.length > 0 ? `Ready to price: ${ready.map((s) => s.name).join(', ')}.` : '';
  });
}
