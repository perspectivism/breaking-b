import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { Observable, type Subscription, of, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Patience } from './patience';

describe('Asking again while Breaking B is not ready (WS-07, API-03)', () => {
  let ready: boolean;
  let status: number;
  let why: { reason: string } | null;
  let sent: string[];
  let patience: Patience;
  const running: Subscription[] = [];

  beforeEach(() => {
    vi.useFakeTimers();
    [ready, status, why, sent, patience] = [false, 503, null, [], new Patience()];
  });
  afterEach(() => {
    running.splice(0).forEach((s) => {
      s.unsubscribe();
    });
    vi.useRealTimers();
  });

  const refused = () =>
    new HttpErrorResponse({
      status,
      error: why,
      headers: new HttpHeaders({ 'Retry-After': '5' }),
    });
  function ask(name: string, unasked = true) {
    const got = { answer: '', failed: false };
    const subscription = new Observable<string>((to) => {
      sent.push(name);
      return (ready ? of(name) : throwError(refused)).subscribe(to);
    })
      .pipe(patience.patient(unasked))
      .subscribe({ next: (v) => (got.answer = v), error: () => (got.failed = true) });
    running.push(subscription);
    return { got, subscription };
  }

  it('sends one request at a time, however many wait, and the rest once one gets through', () => {
    const asks = Array.from({ length: 40 }, (_, i) => ask(String(i)));
    expect(sent).toHaveLength(40);
    vi.advanceTimersByTime(60_000);
    expect(sent).toHaveLength(52);
    ready = true;
    vi.advanceTimersByTime(5000);
    expect(asks.map((a) => a.got.answer)).toEqual(asks.map((_, i) => String(i)));
    expect(sent).toHaveLength(92);
  });

  it('says that Breaking B is starting, and waits past half a minute for it to end', () => {
    const price = ask('price', false);
    expect(patience.starting()).toBe(false);
    why = { reason: 'starting' };
    vi.advanceTimersByTime(5000);
    expect(patience.starting()).toBe(true);
    vi.advanceTimersByTime(60_000);
    expect(price.got.failed).toBe(false);
    ready = true;
    vi.advanceTimersByTime(5000);
    expect(price.got.answer).toBe('price');
    expect(patience.starting()).toBe(false);
  });

  it('sends an upload again only while Breaking B is starting (BULK-01)', () => {
    const upload = () => {
      const got = { answer: '', failed: false };
      running.push(
        new Observable<string>((to) => {
          sent.push('file');
          return (ready ? of('file') : throwError(refused)).subscribe(to);
        })
          .pipe(patience.untilStarted())
          .subscribe({ next: (v) => (got.answer = v), error: () => (got.failed = true) }),
      );
      return got;
    };
    why = { reason: 'starting' };
    const waits = upload();
    expect(patience.starting()).toBe(true);
    vi.advanceTimersByTime(120_000);
    expect(waits).toEqual({ answer: '', failed: false });
    ready = true;
    vi.advanceTimersByTime(5000);
    expect([waits.answer, patience.starting()]).toEqual(['file', false]);

    // Busy, a lost connection and a refusal are for the person, who may have sent the file already.
    [ready, why] = [false, null];
    for (status of [0, 422, 429, 503]) {
      const before = sent.length;
      expect(upload().failed).toBe(true);
      vi.advanceTimersByTime(60_000);
      expect([sent.length, patience.starting()]).toEqual([before + 1, false]);
    }
    // One that starts for too long is told so.
    [status, why] = [503, { reason: 'starting' }];
    const never = upload();
    vi.advanceTimersByTime(310_000);
    expect(never.failed).toBe(true);
  });

  it('sends what a person waits for first, and says it failed after half a minute', () => {
    ask('line');
    const price = ask('price', false);
    vi.advanceTimersByTime(5000);
    expect(sent).toEqual(['line', 'price', 'price']);
    vi.advanceTimersByTime(25_001);
    expect(price.got.failed).toBe(true);
  });

  it('stops for a request no longer wanted, and the next takes its turn', () => {
    const first = ask('first');
    ask('second');
    first.subscription.unsubscribe();
    vi.advanceTimersByTime(5000);
    expect(sent).toEqual(['first', 'second', 'second']);
  });

  it('waits out the request limit for what a line asks, and tells a person at once', () => {
    status = 429;
    const line = ask('line');
    const price = ask('price', false);
    expect(price.got.failed).toBe(true);
    ready = true;
    vi.advanceTimersByTime(5000);
    expect(line.got.answer).toBe('line');
  });

  it('sends what a line asks again at once when its connection is lost, then waits its turn', () => {
    status = 0;
    const line = ask('line');
    vi.advanceTimersByTime(500);
    expect(sent).toEqual(['line', 'line']);
    vi.advanceTimersByTime(4999);
    expect(sent).toHaveLength(2);
    ready = true;
    vi.advanceTimersByTime(1);
    expect(line.got.answer).toBe('line');
  });

  it('fails at once for a request Breaking B refuses, and lets the others go', () => {
    const waits = ask('waits');
    status = 422;
    const wrong = ask('wrong');
    expect(wrong.got.failed).toBe(true);
    expect(waits.got.failed).toBe(true);
    expect(sent).toEqual(['waits', 'wrong', 'waits']);
  });
});
