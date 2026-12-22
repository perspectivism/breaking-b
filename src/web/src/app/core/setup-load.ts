import { Injectable, inject, signal } from '@angular/core';
import { Loads, loadFailure, loadOutcome } from './loads';

/** What the banner shows of the load setup started: a sentence, and the releases done and in all while it runs. */
export interface SetupLoadState {
  readonly text: string;
  readonly running: boolean;
  readonly done: number;
  readonly total: number;
}

/**
 * The load of the current year that Finish setup starts (ADM-10, ADR 0063), followed here rather than on the setup
 * screen, so its progress shows above every screen until it ends and the Admin dismisses it.
 */
@Injectable({ providedIn: 'root' })
export class SetupLoad {
  private readonly loads = inject(Loads);
  readonly state = signal<SetupLoadState | null>(null);

  /** Loads all of the year; `before` says what setup already did, such as a license it could not accept. */
  async start(year: number, before = ''): Promise<void> {
    const name = String(year);
    this.state.set({
      text: `${before}Asking to load Medicare data for ${name}…`,
      running: true,
      done: 0,
      total: 0,
    });
    try {
      const end = await this.loads.follow({ year }, (status) => {
        const done = status.releases.filter((r) => r.status !== 'loading').length;
        this.state.set({
          text:
            status.status === 'loading'
              ? `${before}Loading Medicare data for ${name}: ${String(done)} of ${String(status.releases.length)} releases done. It runs on the server, so you can keep working.`
              : `${before}${name}: ${loadOutcome(status)}`,
          running: status.status === 'loading',
          done,
          total: status.releases.length,
        });
      });
      this.state.set({
        text: `${before}${name}: ${loadOutcome(end)}`,
        running: false,
        done: 0,
        total: 0,
      });
    } catch (error) {
      this.state.set({
        text: `${before}Medicare data for ${name}: ${loadFailure(error)}`,
        running: false,
        done: 0,
        total: 0,
      });
    }
  }

  dismiss(): void {
    this.state.set(null);
  }
}
