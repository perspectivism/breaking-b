import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Loads } from './loads';
import { SetupLoad, type LoadProgress, stillLoading } from './setup-load';

const url = '/api/v1/admin/setup/progress';

describe('what is still on its way', () => {
  it.each([
    [{ done: 1 }, true],
    [{ earlierYears: [2025] }, true],
    [{ systems: [{ system: 'asc', state: 'missing', reason: 'retrying' }] }, false],
    // An Admin or Medicare must act first: the message can be put away.
    [{ systems: [{ system: 'asc', state: 'missing', reason: 'review' }] }, false],
    [{ systems: [{ system: 'asc', state: 'missing', reason: 'unpublished' }] }, false],
    [{}, false],
  ])('%o: %s [ADM-10]', (change, expected) => {
    const progress = { done: 2, total: 2, earlierYears: [], systems: [], ...change };
    expect(stillLoading(progress as unknown as LoadProgress)).toBe(expected);
  });
});

describe('the load after setup', () => {
  afterEach(() => {
    TestBed.inject(SetupLoad).dismiss();
    vi.useRealTimers();
  });

  it('goes on after the load ends until every service can be priced [ADM-10] [WS-10]', async () => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const http = TestBed.inject(HttpTestingController);
    const load = TestBed.inject(SetupLoad);
    const loaded = TestBed.inject(Loads).loaded;
    const answer = async (state: string, earlierYears: number[] = []) => {
      http
        .expectOne(url)
        .flush({ done: 2, total: 2, systems: [{ system: 'asc', state }], earlierYears });
      await vi.advanceTimersByTimeAsync(0);
    };

    load.start();
    await answer('missing');
    expect(load.state()?.running).toBe(false);
    expect(localStorage.getItem('breaking-b.setup-load')).toBe('1');
    const before = loaded();

    await vi.advanceTimersByTimeAsync(5000);
    http.expectNone(url);
    await vi.advanceTimersByTimeAsync(25_000);
    await answer('ready', [2025]);
    await vi.advanceTimersByTimeAsync(30_000);
    await answer('ready');
    // The page reads its rates again, and nothing is left to follow.
    expect(loaded()).toBe(before + 1);
    expect(localStorage.getItem('breaking-b.setup-load')).toBeNull();
    await vi.advanceTimersByTimeAsync(60_000);
    http.expectNone(url);
  });
});
