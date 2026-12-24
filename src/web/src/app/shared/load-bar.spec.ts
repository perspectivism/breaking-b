import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { LoadBar, timeLeft } from './load-bar';

const progress = (change: object = {}) => ({
  files: 0,
  done: 0,
  total: 0,
  percent: 0,
  minutesLeft: null,
  current: null,
  saving: false,
  checking: false,
  systems: [],
  earlierYears: [],
  ...change,
});

describe('the load bar', () => {
  async function shown(change: object): Promise<HTMLElement> {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    const fixture = TestBed.createComponent(LoadBar);
    fixture.componentRef.setInput('progress', progress(change));
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  it('says what happens, the time left, the step, and what can be priced [ADM-10]', async () => {
    const page = await shown({
      done: 3,
      total: 35,
      percent: 38,
      minutesLeft: 6,
      current: 'Ambulance fee schedule',
      saving: true,
      checking: true,
      systems: [
        { system: 'physician-fee-schedule', state: 'waiting', minutesLeft: 4 },
        { system: 'asc', state: 'ready', minutesLeft: null },
      ],
    });
    expect(page.textContent).toContain('About 6 minutes left');
    expect(page.textContent).toContain('Saving to the database: Ambulance fee schedule');
    expect(page.textContent).toContain('38%');
    expect(page.querySelector('progress')?.value).toBe(38);
    // One line says how much can be priced; the services are under it, folded.
    expect(page.querySelector('summary')?.textContent.trim()).toBe(
      'You can price 1 of 2 kinds of service now.',
    );
    expect(page.querySelector('details')?.open).toBe(false);
    // What can be priced and what cannot yet are told apart by their headings.
    expect([...page.querySelectorAll('h3')].map((h) => h.textContent)).toEqual([
      'You can price these now',
      'Available soon: still downloading or being saved',
    ]);
    // Ready first, each with its words, never color alone.
    expect([...page.querySelectorAll('li')].map((l) => l.textContent.trim())).toEqual([
      expect.stringMatching(/^Ambulatory surgical center\s*Ready to price$/),
      expect.stringMatching(/^Physician fee schedule\s*Ready in about 4 min$/),
    ]);
  });

  it('says that nothing can be priced yet, and when the first prices come [ADM-10] [ENG-14]', async () => {
    const page = await shown({
      total: 35,
      checking: true,
      systems: [
        { system: 'asc', state: 'waiting', minutesLeft: 7 },
        { system: 'physician-fee-schedule', state: 'loading', minutesLeft: 3 },
      ],
    });
    expect(page.textContent).toContain('Nothing can be priced yet');
    expect(page.textContent).toContain('The first prices are ready to use in about 3 minutes.');
  });

  it('lists the soonest first, whatever loads now [ADM-10]', async () => {
    const page = await shown({
      total: 35,
      checking: true,
      systems: [
        { system: 'asc', state: 'loading', minutesLeft: 6 },
        { system: 'anesthesia', state: 'waiting', minutesLeft: 2 },
      ],
    });
    expect([...page.querySelectorAll('li')].map((l) => l.textContent.trim())).toEqual([
      expect.stringMatching(/^Anesthesia/),
      expect.stringMatching(/^Ambulatory surgical center/),
    ]);
  });

  /** The load over, with these services left without prices for these reasons, and one that is ready. */
  const over = (reasons: Readonly<Record<string, string>>) => ({
    done: 35,
    total: 35,
    percent: 100,
    checking: true,
    systems: [
      { system: 'dmepos', state: 'ready', minutesLeft: null, reason: null },
      ...Object.entries(reasons).map(([system, reason]) => ({
        system,
        state: 'missing',
        minutesLeft: null,
        reason,
      })),
    ],
  });
  const line = (page: HTMLElement) =>
    page.querySelector('p')?.textContent.replaceAll(/\s+/g, ' ').trim();

  it('says in one line what to do about services without prices, and folds the rest [ADM-10] [ENG-14]', async () => {
    const page = await shown(over({ asc: 'retrying', opps: 'license', anesthesia: 'review' }));
    expect(page.querySelector('h2')?.textContent).toBe(
      '1 of 4 kinds of service are ready to price',
    );
    // What waits for an Admin first, with the way there.
    expect(line(page)).toMatch(
      /^Hospital outpatient.* needs a license first\. Read and accept it$/,
    );
    expect(page.querySelector('p a')?.getAttribute('href')).toBe('/admin/licenses');
    expect(page.querySelector('details')?.open).toBe(false);
    expect(page.querySelector('summary')?.textContent).toBe('Which ones, and why');
    expect([...page.querySelectorAll('li app-status')].map((l) => l.textContent.trim())).toEqual([
      'Needs a license',
      'A file is on hold',
      'Could not be loaded; trying again',
    ]);
  });

  it('says that nothing needs doing when the files download in the background [ADM-10]', async () => {
    const page = await shown(over({ asc: 'retrying', anesthesia: 'unpublished' }));
    expect(line(page)).toBe(
      'Prices for the other 2 kinds of service are still downloading in the background or not published by Medicare yet. You do not need to do anything: this page tells you when they are ready to use.',
    );
    TestBed.resetTestingModule();
    expect(line(await shown(over({ asc: 'unpublished' })))).toMatch(
      /^Medicare has not published prices for Ambulatory surgical center yet\. /,
    );
    expect(page.querySelector('a')).toBeNull();
    // One of three can be priced.
    expect(page.querySelector('progress')?.value).toBe(33);
  });

  it('puts the next step first during setup, and says who tells when the rest is ready [ADM-10]', async () => {
    const next = 'Accept the licenses above to start pricing.';
    const during = async (reasons: Record<string, string>, some = true) => {
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({ providers: [provideRouter([])] });
      const fixture = TestBed.createComponent(LoadBar);
      const left = over(reasons);
      fixture.componentRef.setInput('next', next);
      fixture.componentRef.setInput(
        'progress',
        progress({ ...left, systems: left.systems.slice(some ? 0 : 1) }),
      );
      await fixture.whenStable();
      const page = fixture.nativeElement as HTMLElement;
      // No other page opens yet, so nothing links away.
      expect(page.querySelector('a')).toBeNull();
      return { heading: page.querySelector('h2')?.textContent, line: line(page) };
    };
    expect((await during({ asc: 'retrying', opps: 'saving' })).line).toBe(
      `${next} Prices for the other 2 kinds of service are still downloading in the background, and a message at the top of the page tells you when they are ready to use.`,
    );
    expect(await during({ asc: 'retrying' }, false)).toEqual({
      heading: 'No prices are ready to use yet',
      line: `${next} Prices for Ambulatory surgical center are still downloading in the background, and a message at the top of the page tells you when they are ready to use.`,
    });
    expect((await during({ asc: 'license', opps: 'license', pfs: 'retrying' })).line).toBe(
      `${next} 2 kinds of service load once their licenses are accepted.`,
    );
    expect((await during({ asc: 'saving' })).line).toContain(
      'are being processed in the background',
    );
    expect((await during({ asc: 'review' })).line).toBe(
      `${next} Breaking B then shows what Ambulatory surgical center still needs.`,
    );
    // Nothing can be priced before setup is finished, so it does not say so.
    expect((await during({})).line).toBe(next);
  });

  it('says it is starting, then that it is done [ADM-10]', async () => {
    expect((await shown({})).textContent).toContain('Connecting to Medicare’s website');
    TestBed.resetTestingModule();
    const ended = await shown({ done: 35, total: 35, percent: 100, checking: true });
    expect(ended.textContent).toContain('You can price claims now.');
    expect(ended.querySelector('progress')).toBeNull();
    TestBed.resetTestingModule();
    const later = await shown({
      done: 35,
      total: 35,
      percent: 100,
      checking: true,
      earlierYears: [2025],
      earlierPercent: 40,
    });
    // The bar goes on for them.
    expect(later.querySelector('progress')?.value).toBe(40);
    expect(later.textContent).toContain(
      'Medicare’s files for 2025 are still loading in the background.',
    );
    TestBed.resetTestingModule();
    const three = await shown({
      done: 35,
      total: 35,
      percent: 100,
      earlierYears: [2025, 2024, 2023],
    });
    expect(three.textContent).toContain('Medicare’s files for 2023, 2024, and 2025 are still');
  });

  it('gives the time left in whole minutes [ADM-10]', () => {
    expect(timeLeft(null)).toBe('Working out the time left…');
    expect(timeLeft(1)).toBe('About a minute left');
    expect(timeLeft(12)).toBe('About 12 minutes left');
  });
});
