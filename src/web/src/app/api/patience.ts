import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, signal } from '@angular/core';
import {
  type MonoTypeOperatorFunction,
  Observable,
  defer,
  mergeMap,
  race,
  retry,
  tap,
  throwError,
  timer,
} from 'rxjs';

/** How long, in milliseconds, a request a person waits for is sent again before it says why it failed. */
const asked = 30_000;
/** The same for what a line asks by itself, which nothing on the page asks again. */
const background = 300_000;
/** How soon, in milliseconds, one that lost its connection is sent again the first time: most often only that one did. */
const dropped = 500;
/** The seconds to wait where the answer does not say. */
const pause = 5;

/** A request that waits for its turn to be sent again. */
interface Waiter {
  readonly go: () => void;
}

/**
 * Sends a lookup or an estimate again while Breaking B is still reading its data, so whoever opens the page as it starts
 * sees it wait and then answer, not fail (WS-07). One request at a time asks whether Breaking B is ready, as often as its
 * answer says; the others follow the first that gets through. So a claim of many lines does not use up the person's
 * requests before the first answer (API-03).
 */
@Injectable({ providedIn: 'root' })
export class Patience {
  private readonly waiting: Waiter[] = [];
  private next: ReturnType<typeof setTimeout> | undefined;
  private readonly notYet = signal(false);

  /** Breaking B said it is still starting, and nothing has got through since. */
  readonly starting = this.notYet.asReadonly();

  /** Only for a request that changes nothing: it can be sent more than once. */
  patient<T>(unasked = false): MonoTypeOperatorFunction<T> {
    return (source) =>
      defer(() => {
        const began = Date.now();
        return source.pipe(
          this.answered(),
          retry({
            delay: (error: unknown, times: number) => {
              const fail = () => throwError(() => error);
              // A start ends, so whoever waits for it is not told that something failed.
              const until = began + (unasked || isStarting(error) ? background : asked);
              const again =
                unasked && times === 1 && statusOf(error) === 0
                  ? timer(dropped)
                  : this.again(error, unasked);
              return again
                ? race(again, timer(Math.max(0, until - Date.now())).pipe(mergeMap(fail)))
                : fail();
            },
          }),
        );
      });
  }

  /**
   * Sends an upload again while Breaking B is still starting, which it says before it reads any of it, and for nothing
   * else: any other failure is the person's to see (BULK-01).
   */
  untilStarted<T>(): MonoTypeOperatorFunction<T> {
    return (source) =>
      defer(() => {
        const until = Date.now() + background;
        return source.pipe(
          this.answered(),
          retry({
            delay: (error: unknown) => {
              const again = this.again(error, false);
              return again && isStarting(error) && Date.now() < until
                ? again
                : throwError(() => error);
            },
          }),
        );
      });
  }

  private answered<T>(): MonoTypeOperatorFunction<T> {
    return tap({
      next: () => {
        this.release();
      },
      error: (error: unknown) => {
        // A refusal is an answer too: Breaking B is ready.
        if (![0, 429, 503].includes(statusOf(error))) {
          this.release();
        }
      },
    });
  }

  /** When to send it again; null for a failure that asking again does not change. */
  private again(error: unknown, unasked: boolean): Observable<unknown> | null {
    const status = statusOf(error);
    this.notYet.set(isStarting(error));
    const seconds =
      (error instanceof HttpErrorResponse && Number(error.headers.get('Retry-After'))) || pause;
    if (status === 503 || (unasked && status === 0)) {
      return this.turn(seconds, unasked);
    }
    return unasked && status === 429 ? timer(seconds * 1000) : null;
  }

  /** Emits when it is this request's turn, or once another got through; what a person waits for goes first. */
  private turn(seconds: number, unasked: boolean): Observable<void> {
    return new Observable((subscriber) => {
      const waiter: Waiter = {
        go: () => {
          subscriber.next();
          subscriber.complete();
        },
      };
      if (unasked) {
        this.waiting.push(waiter);
      } else {
        this.waiting.unshift(waiter);
      }
      this.schedule(seconds);
      return () => {
        const at = this.waiting.indexOf(waiter);
        if (at >= 0) {
          this.waiting.splice(at, 1);
        }
      };
    });
  }

  private schedule(seconds: number): void {
    this.next ??= setTimeout(() => {
      this.next = undefined;
      this.waiting.shift()?.go();
      if (this.waiting.length > 0) {
        this.schedule(seconds);
      }
    }, seconds * 1000);
  }

  private release(): void {
    this.notYet.set(false);
    for (const waiter of this.waiting.splice(0)) {
      waiter.go();
    }
  }
}

function isStarting(error: unknown): boolean {
  return (
    error instanceof HttpErrorResponse &&
    (error.error as { reason?: string } | null)?.reason === 'starting'
  );
}

function statusOf(error: unknown): number {
  return error instanceof HttpErrorResponse ? error.status : -1;
}
