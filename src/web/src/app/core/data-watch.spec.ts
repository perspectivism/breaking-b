import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { DataWatch } from './data-watch';
import { Loads } from './loads';

describe('an open page', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it('notices newer data without a reload, and never older data [WS-10]', () => {
    const watch = TestBed.inject(DataWatch);
    const loads = TestBed.inject(Loads);
    const http = TestBed.inject(HttpTestingController);
    const answer = (bundleId: string): void => {
      http.expectOne('/api/v1/data-version').flush({ bundleId, stillLoading: false });
    };
    vi.advanceTimersByTime(60_000);
    http.expectNone('/api/v1/data-version');

    watch.start();
    answer('9');
    expect([watch.bundle(), loads.loaded()]).toEqual([9, 0]);
    vi.advanceTimersByTime(60_000);
    answer('10');
    expect([watch.bundle(), loads.loaded()]).toEqual([10, 1]);
    // A copy of the server that is a moment behind is no news.
    vi.advanceTimersByTime(60_000);
    answer('9');
    expect([watch.bundle(), loads.loaded()]).toEqual([10, 1]);
  });
});
