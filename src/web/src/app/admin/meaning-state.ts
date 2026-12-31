import { Component, DestroyRef, inject, input, linkedSignal } from '@angular/core';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { AdminApi } from './admin-api';

type State = Schemas['MeaningState'];

/** How often it is read while something moves, and otherwise, in milliseconds: new texts come after a data update. */
const [moving, resting] = [5000, 60_000];

/** What an Admin reads about it, after "Search by meaning: "; an empty text shows nothing. */
export function meaningText(m: State): string {
  const words = 'Until it is ready, search matches codes and words.';
  switch (m.state) {
    case 'starting':
      return `starting. This can take a few minutes. ${words}`;
    case 'empty':
      return 'nothing to prepare yet. It starts once codes or documents have loaded.';
    case 'preparing':
      return `getting ready, ${progress(m)}. ${words}`;
    case 'ready':
      return 'ready.';
    case 'updating':
      return `ready. Adding new texts, ${progress(m)}.`;
    case 'stopped':
      return `stopped${m.percent === null ? '' : ` at ${String(m.percent)}%`}. ${m.problem ?? ''} ${
        m.usable ? 'Search still uses what was prepared before.' : words
      }`;
    default:
      return '';
  }
}

function progress(m: State): string {
  const minutes = Number(m.minutesLeft ?? 0);
  const left =
    minutes > 0 ? `, about ${String(minutes)} ${minutes === 1 ? 'minute' : 'minutes'} left` : '';
  return `${String(m.percent ?? 0)}% done${left}`;
}

/** How far search by meaning is, in the AI row of Status and Settings, read again as it moves (ADM-06, AI-02). */
@Component({
  selector: 'app-meaning-state',
  imports: [Status],
  styles: `
    :host {
      display: block;
    }

    /* The sentence beside it says the same, so it is for the eye only. */
    .bar {
      display: block;
      max-width: 24rem;
      height: 0.375rem;
      margin-block-start: var(--space-2);
      border-radius: var(--radius-control);
      background: var(--color-line);
      overflow: hidden;
    }

    .bar span {
      display: block;
      height: 100%;
      background: var(--color-accent);
      transition: width var(--motion-bar) var(--motion-easing);
    }
  `,
  template: `
    @if (state(); as m) {
      @if (m.state === 'stopped') {
        <app-status kind="caution">Search by meaning: {{ text(m) }}</app-status>
      } @else if (text(m)) {
        Search by meaning: {{ text(m) }}
      }
      @if (m.state === 'preparing' || m.state === 'updating') {
        <span class="bar" aria-hidden="true"><span [style.width.%]="m.percent ?? 0"></span></span>
      }
    }
  `,
})
export class MeaningStateLine {
  /** What the page already read, so the line is there at once. */
  readonly first = input<State | null>(null);
  protected readonly state = linkedSignal(() => this.first());
  protected readonly text = meaningText;
  private readonly api = inject(AdminApi);
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor() {
    const reading = this.api;
    let ended = false;
    const again = () => {
      if (!ended) {
        const now = this.state()?.state;
        const moves = now === 'starting' || now === 'preparing' || now === 'updating';
        this.timer = setTimeout(read, moves ? moving : resting);
      }
    };
    const read = () => {
      reading.meaning().subscribe({
        next: (state) => {
          this.state.set(state);
          again();
        },
        // What was read before stays; the next reading may go through.
        error: again,
      });
    };
    inject(DestroyRef).onDestroy(() => {
      ended = true;
      clearTimeout(this.timer);
    });
    read();
  }
}
