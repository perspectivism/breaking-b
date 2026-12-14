import { HttpErrorResponse } from '@angular/common/http';
import { loadFailure } from './loads';

describe('loadFailure (ING-23)', () => {
  it("says why the server refused the load, such as a year someone else's load emptied", () => {
    const error = new HttpErrorResponse({
      status: 400,
      error: { errors: [{ field: 'year', message: 'Nothing listed for 2026 is left to load.' }] },
    });
    expect(loadFailure(error)).toBe('Nothing listed for 2026 is left to load.');
  });

  it('falls back to a general message when the server gives no reason', () => {
    expect(loadFailure(new HttpErrorResponse({ status: 500 }))).toBe(
      'The load could not be started. Try again.',
    );
  });
});
