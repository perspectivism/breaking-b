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

/** How often the load is looked at, in milliseconds. */
const every = 5000;
const key = 'breaking-b.setup-load';

/** Whether everything Breaking B set out to load has been. */
export function loadEnded(progress: LoadProgress): boolean {
  return Number(progress.total) > 0 && Number(progress.done) >= Number(progress.total);
}

/**
 * The load of Medicare's files after setup (ADM-10, ADR 0063). It began when Breaking B started and goes on with what
 * the accepted licenses let in, so it is followed here, above every screen, until it ends; a reload keeps following.
 */
@Injectable({ providedIn: 'root' })
export class SetupLoad {
  private readonly http = inject(HttpClient);
  private readonly loads = inject(Loads);
  private readonly account = inject(AccountService);
  readonly state = signal<SetupLoadState | null>(null);
  private timer: ReturnType<typeof setInterval> | undefined;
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
    clearInterval(this.timer);
    remember(false);
    this.state.set(null);
  }

  private follow(before: string): void {
    clearInterval(this.timer);
    this.systems = null;
    this.state.set({ before, progress: null, running: true });
    this.timer = setInterval(() => {
      if (!document.hidden) {
        void this.look();
      }
    }, every);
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
    if (!state?.running) {
      return;
    }
    const running = !loadEnded(progress);
    this.state.set({ ...state, progress, running });
    // What was read from the old data is read again once more can be priced, and at the end.
    const systems = progress.systems.map((s) => s.system + s.state).join();
    const more = this.systems !== null && systems !== this.systems;
    this.systems = systems;
    if (more || !running) {
      this.loads.loaded.update((n) => n + 1);
    }
    if (!running) {
      clearInterval(this.timer);
      remember(false);
      this.account.refresh();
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
