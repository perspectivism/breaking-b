import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { loadFailure } from './loads';

describe('loadFailure (ING-23)', () => {
  it("says why the server refused the load, such as a year someone else's load emptied", () => {
    const error = new HttpErrorResponse({
      status: 400,
      error: { errors: [{ field: 'year', message: 'Nothing listed for 2026 is left to load.' }] },
    });
    expect(loadFailure(error)).toBe('Nothing listed for 2026 is left to load.');
  });

  it('says how long to wait when a limit is reached (API-03)', () => {
    const limited = (seconds: string) =>
      loadFailure(
        new HttpErrorResponse({
          status: 429,
          headers: new HttpHeaders({ 'Retry-After': seconds }),
        }),
      );
    expect(limited('1500')).toBe(
      'Too many loads and jobs were started this hour. Try again in 25 minutes.',
    );
    expect(limited('20')).toBe('Too many requests. Wait a minute and try again.');
    expect(loadFailure(new HttpErrorResponse({ status: 429 }))).toBe(
      'Too many requests. Wait a minute and try again.',
    );
  });

  it('falls back to a general message when the server gives no reason', () => {
    expect(loadFailure(new HttpErrorResponse({ status: 500 }))).toBe(
      'The load could not be started. Try again.',
    );
  });
});

describe('loadFailure with errors not in the expected shape (ING-23)', () => {
  it('does not throw on errors given as an object or with empty entries', () => {
    const general = 'The load could not be started. Try again.';
    expect(
      loadFailure(new HttpErrorResponse({ status: 400, error: { errors: { year: ['x'] } } })),
    ).toBe(general);
    expect(loadFailure(new HttpErrorResponse({ status: 400, error: { errors: [null] } }))).toBe(
      general,
    );
  });
});
