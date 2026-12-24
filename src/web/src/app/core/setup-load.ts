import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { AccountService } from './account';
import { Loads } from './loads';

export type LoadProgress = Schemas['SetupProgress'];

/** What the banner shows after setup: how far the load is, and what setup could not do, such as accept a license. */
export interface SetupLoadState {
  readonly before: string;
  readonly progress: LoadProgress | null;
  readonly running: boolean;
}

/** How often the load is looked at, in milliseconds: while it runs, and once it ended without some prices. */
const every = 5000;
const everyAfter = 30_000;
const key = 'breaking-b.setup-load';

/** Whether everything Breaking B set out to load has been. */
export function loadEnded(progress: LoadProgress): boolean {
  return Number(progress.total) > 0 && Number(progress.done) >= Number(progress.total);
}

/**
 * Whether anything is still on its way: this year's files, one that is tried again or being saved, or an earlier year's.
 * What waits for an Admin or for Medicare does not count, so its message can be put away.
 */
export function stillLoading(progress: LoadProgress): boolean {
  return (
    !loadEnded(progress) ||
    progress.earlierYears.length > 0 ||
    progress.systems.some((s) => s.reason === 'retrying' || s.reason === 'saving')
  );
}

/**
 * The load of Medicare's files after setup (ADM-10, ADR 0063). It began when Breaking B started and goes on with what
 * the accepted licenses let in, so it is followed here, above every screen, until every service can be priced or the
 * message is dismissed; a reload keeps following.
 */
@Injectable({ providedIn: 'root' })
export class SetupLoad {
  private readonly http = inject(HttpClient);
  private readonly loads = inject(Loads);
  private readonly account = inject(AccountService);
  readonly state = signal<SetupLoadState | null>(null);
  private timer: ReturnType<typeof setInterval> | undefined;
  private pace = 0;
  private systems: string | null = null;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      clearInterval(this.timer);
    });
  }

  /** Setup is done; `before` says what it could not do. */
  start(before = ''): void {
    remember(true);
    this.follow(before);
  }

  /** After a reload in the browser that finished setup: goes on if the load had not ended. */
  resume(): void {
    if (this.state() === null && remembered()) {
      this.follow('');
    }
  }

  dismiss(): void {
    this.lookEvery(0);
    remember(false);
    this.state.set(null);
  }

  /** Looks again at this pace; 0 stops. */
  private lookEvery(pace: number): void {
    if (pace === this.pace) {
      return;
    }
    clearInterval(this.timer);
    this.pace = pace;
    if (pace > 0) {
      this.timer = setInterval(() => {
        if (!document.hidden) {
          void this.look();
        }
      }, pace);
    }
  }

  private follow(before: string): void {
    this.systems = null;
    this.state.set({ before, progress: null, running: true });
    this.lookEvery(every);
    void this.look();
  }

  private async look(): Promise<void> {
    let progress: LoadProgress;
    try {
      progress = await firstValueFrom(this.http.get<LoadProgress>('/api/v1/admin/setup/progress'));
    } catch {
      return; // The next look says.
    }
    const state = this.state();
    if (state === null) {
      return;
    }
    const running = !loadEnded(progress);
    this.state.set({ ...state, progress, running });
    // What was read from the old data is read again once more can be priced, and at the end.
    const systems = progress.systems.map((s) => s.system + s.state).join();
    const more = this.systems !== null && systems !== this.systems;
    this.systems = systems;
    const ended = state.running && !running;
    if (more || ended) {
      this.loads.loaded.update((n) => n + 1);
    }
    if (ended || (more && !running)) {
      this.account.refresh();
    }
    // Without some prices it is not over: a file tried again, approved or let in by a license brings them in. Nor is it
    // while earlier years load.
    const unfinished =
      progress.systems.some((s) => s.state === 'missing') || progress.earlierYears.length > 0;
    this.lookEvery(running ? every : unfinished ? everyAfter : 0);
    if (!running && !unfinished) {
      remember(false);
    }
  }
}

function remember(on: boolean): void {
  try {
    if (on) {
      localStorage.setItem(key, '1');
    } else {
      localStorage.removeItem(key);
    }
  } catch {
    // Without storage the banner ends with the page.
  }
}

function remembered(): boolean {
  try {
    return localStorage.getItem(key) !== null;
  } catch {
    return false;
  }
}
