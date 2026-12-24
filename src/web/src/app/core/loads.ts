import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Api, type LoadWhat, type Schemas } from '../api/api';

type LoadStatus = Schemas['LoadStatusBody'];

/** How long to wait between checks when the server does not say, in seconds. */
const defaultWait = 5;

const refusals: Readonly<Partial<Record<string, string>>> = {
  needsAdminReview: "It needs an Admin's review before it can be used.",
  notFound: 'The publisher no longer lists it.',
  notPermitted: 'Your account cannot load Medicare data. Ask an Admin to load it.',
  termsUnverified:
    "The publisher's terms for it have not been checked yet, so an Admin must load it.",
  tooOld: 'It is older than your account may load. Ask an Admin to load it.',
};

/** Why a release was refused or failed, in plain language. */
export function loadReason(release: Schemas['LoadedRelease']): string {
  const reason = release.reason ?? '';
  return refusals[reason] ?? (reason ? `The load failed: ${reason}` : 'The load failed.');
}

/** What a finished load means for the person who asked, in a sentence. */
export function loadOutcome(status: LoadStatus): string {
  switch (status.status) {
    case 'complete':
      return 'Medicare data loaded.';
    case 'partial':
      return 'Some of the Medicare data loaded; the rest did not.';
    case 'loading':
      return 'Loading Medicare data. You can keep working; this page says when it is ready.';
    default:
      return 'The Medicare data did not load.';
  }
}

/**
 * Starts loads and follows them until they end (ING-23). The job runs on the server; a page left before the end gets no
 * more updates, while the checks go on, so other pages learn when the data changed.
 */
@Injectable({ providedIn: 'root' })
export class Loads {
  private readonly api = inject(Api);
  /** Raised when a load followed on any page ends with data loaded, so what was read from the old data is read again. */
  readonly loaded = signal(0);
  /** How the last load followed on any page ended, failed ones included. */
  readonly ended = signal<LoadStatus | null>(null);

  /**
   * Asks for the releases, or all of a year, joining any load already running, then checks as often as the server
   * asks until the load ends. Each status goes to `update` until `stopped` says the page is gone; the last is returned.
   */
  async follow(
    what: LoadWhat,
    update: (status: LoadStatus) => void,
    stopped: () => boolean = () => false,
  ): Promise<LoadStatus> {
    const first = await firstValueFrom(this.api.load(what));
    const tell = (next: LoadStatus): void => {
      if (!stopped()) {
        update(next);
      }
    };
    let status = first.body as LoadStatus;
    tell(status);
    const wait = Math.min(60, Math.max(1, Number(first.headers.get('Retry-After')) || defaultWait));
    while (status.status === 'loading') {
      await new Promise((resolve) => setTimeout(resolve, wait * 1000));
      status = await firstValueFrom(this.api.loadStatus(status.id));
      tell(status);
    }
    this.ended.set(status);
    if (status.status === 'complete' || status.status === 'partial') {
      this.loaded.update((n) => n + 1);
    }
    return status;
  }
}

/** Why a load could not be asked for or followed. */
export function loadFailure(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    if (error.status === 0) {
      return 'Breaking B could not be reached. Check your connection and try again.';
    }
    if (error.status === 403) {
      return 'Your account cannot load Medicare data. Ask an Admin to load it.';
    }
    if (error.status === 429) {
      // The server says how long: jobs and loads are counted by the hour.
      const minutes = Math.ceil(Number(error.headers.get('Retry-After')) / 60);
      return minutes > 1
        ? `Too many loads and jobs were started this hour. Try again in ${String(minutes)} minutes.`
        : 'Too many requests. Wait a minute and try again.';
    }
    // Such as a year whose releases someone else has loaded since the page was read.
    const problem = error.error as { errors?: ({ message?: unknown } | null)[] } | null;
    const errors = problem?.errors;
    const field = Array.isArray(errors)
      ? errors.find((e) => typeof e?.message === 'string')?.message
      : undefined;
    if (error.status === 400 && typeof field === 'string') {
      return field;
    }
  }
  return 'The load could not be started. Try again.';
}
