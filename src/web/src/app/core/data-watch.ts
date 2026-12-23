import { HttpClient } from '@angular/common/http';
import { DOCUMENT, DestroyRef, Injectable, inject, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { Loads } from './loads';

/** How often an open page asks whether newer data is in use, in milliseconds. */
const every = 60_000;

/**
 * Notices data that came into use while the page stayed open, such as by the daily check, so nobody has to reload it
 * (WS-10): live rates are read again, and an estimate says that it was made before. Asked while the page can be seen, and
 * when it is looked at again.
 */
@Injectable({ providedIn: 'root' })
export class DataWatch {
  private readonly http = inject(HttpClient);
  private readonly loads = inject(Loads);
  /** The newest bundle known to be in use; null until it is known. */
  readonly bundle = signal<number | null>(null);
  private started = false;

  constructor() {
    const document = inject(DOCUMENT);
    const look = (): void => {
      if (this.started && !document.hidden) {
        this.look();
      }
    };
    const timer = setInterval(look, every);
    document.addEventListener('visibilitychange', look);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(timer);
      document.removeEventListener('visibilitychange', look);
    });
  }

  /** Once someone is signed in. */
  start(): void {
    if (!this.started) {
      this.started = true;
      this.look();
    }
  }

  private look(): void {
    this.http.get<Schemas['DataVersionResponse']>('/api/v1/data-version').subscribe({
      next: ({ bundleId }) => {
        const [before, now] = [this.bundle(), Number(bundleId ?? 0)];
        // Another copy of the server may be a moment behind: only newer data is news.
        if (before === null || now > before) {
          this.bundle.set(now);
          if (before !== null) {
            this.loads.loaded.update((n) => n + 1);
          }
        }
      },
      error: () => {
        // The next look says.
      },
    });
  }
}
