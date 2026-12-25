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
      '1 of 2 Medicare price lists is ready to use.',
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

  it('says from the start that the year before comes next, and why [ADM-10] [ING-22]', async () => {
    const page = await shown({ total: 35, checking: true, percent: 10, earlierYears: [2025] });
    const year = String(new Date().getFullYear());
    expect(page.querySelector('h2')?.textContent).toBe(
      `Loading Medicare’s prices: ${year} now, 2025 next`,
    );
    expect(page.querySelector('progress')?.getAttribute('aria-label')).toBe(
      `${year} prices loaded`,
    );
  });

  it('tells price lists whose claims may still wait for rules from those that can be priced [ADM-10] [ENG-14]', async () => {
    const systems = [
      { system: 'dmepos', state: 'ready', minutesLeft: null, rulesLoading: false },
      { system: 'opps', state: 'ready', minutesLeft: 5, rulesLoading: true },
    ];
    const page = await shown({ total: 35, checking: true, percent: 68, systems });
    expect(page.querySelector('summary')?.textContent.trim()).toBe(
      'All rates are in. Some claims wait for rules still loading.',
    );
    expect([...page.querySelectorAll('h3')].map((h) => h.textContent)).toEqual([
      'You can price these now',
      'Rates are in; Medicare’s claim rules are still loading',
    ]);
    expect([...page.querySelectorAll('li app-status')].map((l) => l.textContent.trim())).toEqual([
      'Ready to price',
      'Rates ready; rules in about 5 min',
    ]);
    TestBed.resetTestingModule();
    const whole = await shown({
      total: 35,
      checking: true,
      systems: [{ ...systems[1], minutesLeft: null, rulesLoading: false }],
    });
    expect(whole.querySelector('summary')?.textContent.trim()).toBe(
      'All Medicare price lists are ready to use.',
    );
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
    [...page.querySelectorAll('.outcome p')]
      .map((p) => p.textContent.replaceAll(/\s+/g, ' ').trim())
      .join(' | ');

  it('says what happens to the services without prices, for each reason, and folds which [ADM-10] [ENG-14]', async () => {
    const page = await shown(over({ asc: 'retrying', opps: 'license', anesthesia: 'review' }));
    expect(page.querySelector('h2')?.textContent).toBe(
      '1 of 4 Medicare price lists is ready to use',
    );
    // What waits for an Admin first, each with the way there, and together all three.
    expect(line(page)).toMatch(
      /^Prices for Hospital outpatient.* need a license first\. Read and accept it \| Prices for Anesthesia wait until you check a file\. Check it now \| Prices for Ambulatory surgical center could not be loaded yet\. Breaking B tries again every hour\. See why$/,
    );
    expect([...page.querySelectorAll('p a')].map((a) => a.getAttribute('href'))).toEqual([
      '/admin/licenses',
      '/admin/releases',
      '/admin/releases',
    ]);
    // Nothing is on its way, so no bar moves.
    expect(page.querySelector('progress')).toBeNull();
    expect(page.querySelector('details')?.open).toBe(false);
    expect(page.querySelector('summary')?.textContent).toBe('Which ones, and why');
    expect([...page.querySelectorAll('li app-status')].map((l) => l.textContent.trim())).toEqual([
      'Needs a license',
      'A file is on hold',
      'Could not be loaded yet; trying again',
    ]);
  });

  it('says that nothing needs doing when no price list waits for an Admin [ADM-10]', async () => {
    const page = await shown(over({ asc: 'saving', anesthesia: 'unpublished' }));
    expect(line(page)).toBe(
      'Prices for Ambulatory surgical center are being saved now. | Medicare has not published prices for Anesthesia yet. | You do not need to do anything: this page tells you when they are ready to use.',
    );
    expect(page.querySelector('a')).toBeNull();
    // One of three can be priced.
    expect(page.querySelector('progress')?.value).toBe(33);
    TestBed.resetTestingModule();
    expect(line(await shown(over({ asc: 'retrying', opps: 'retrying' })))).toMatch(
      /^The other 2 price lists could not be loaded yet\. /,
    );
    // A check that failed holds no file: what is known about it is on the Status page.
    TestBed.resetTestingModule();
    const failed = await shown(over({ asc: 'unchecked' }));
    expect(line(failed)).toMatch(
      /^Prices for Ambulatory surgical center could not be checked yet\. .* Open Status \| You do not need to do anything/,
    );
    expect(failed.querySelector('p a')?.getAttribute('href')).toBe('/admin/status');
  });

  it('says why its bar moves while only an earlier year loads [ADM-10] [ING-22]', async () => {
    const earlier = { earlierYears: [2025], earlierPercent: 40 };
    const page = await shown({ ...over({ opps: 'license' }), ...earlier });
    expect(page.querySelector('progress')).not.toBeNull();
    expect(line(page)).toContain('Medicare’s 2025 prices are loading now: 40% are in.');
  });

  it('puts the next step first during setup, and says what happens to the rest [ADM-10]', async () => {
    const next = 'Accept the licenses above to start pricing.';
    const during = async (reasons: Record<string, string>, some = true, change: object = {}) => {
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({ providers: [provideRouter([])] });
      const fixture = TestBed.createComponent(LoadBar);
      const left = over(reasons);
      fixture.componentRef.setInput('next', next);
      fixture.componentRef.setInput(
        'progress',
        progress({ ...left, systems: left.systems.slice(some ? 0 : 1), ...change }),
      );
      await fixture.whenStable();
      const page = fixture.nativeElement as HTMLElement;
      // No other page opens yet, so nothing links away.
      expect(page.querySelector('a')).toBeNull();
      return { heading: page.querySelector('h2')?.textContent, line: line(page) };
    };
    const tells = 'A message at the top of the page tells you when they are ready to use.';
    expect((await during({ asc: 'saving', opps: 'saving' })).line).toBe(
      `${next} | The other 2 price lists are being saved now. ${tells}`,
    );
    expect(await during({ asc: 'retrying' }, false)).toEqual({
      heading: 'No prices are ready to use yet',
      line: `${next} | Prices for Ambulatory surgical center could not be loaded yet. Breaking B tries again every hour. ${tells}`,
    });
    expect(
      (await during({ asc: 'license', opps: 'license', 'physician-fee-schedule': 'retrying' }))
        .line,
    ).toBe(
      `${next} | 2 price lists load once their licenses are accepted. Prices for Physician fee schedule could not be loaded yet. Breaking B tries again every hour.`,
    );
    // The way there is said with what it is for.
    expect((await during({ asc: 'review', opps: 'saving', anesthesia: 'saving' })).line).toBe(
      `${next} | Prices for Ambulatory surgical center wait until you check a file. After setup, Breaking B shows you where. 2 price lists are being saved now.`,
    );
    expect((await during({ asc: 'license' })).line).toBe(
      `${next} | Prices for Ambulatory surgical center load once their license is accepted.`,
    );
    expect((await during({}, true, { earlierYears: [2025], earlierPercent: 40 })).line).toBe(
      `${next} | Medicare’s 2025 prices are loading now: 40% are in.`,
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
    // The bar starts again for them, and says what is ready, what loads now and why.
    const year = String(new Date().getFullYear());
    expect(later.querySelector('h2')?.textContent).toBe(
      `${year} prices are ready. Now loading 2025`,
    );
    expect(later.querySelector('progress')?.value).toBe(40);
    expect(later.querySelector('progress')?.getAttribute('aria-label')).toBe('2025 prices loaded');
    expect(later.querySelector('.step')?.textContent).toMatch(/Medicare’s 2025 files\s*40%/);
    expect(line(later)).toBe(
      `You can price ${year} claims now. Breaking B loads 2025 too, because Medicare accepts a claim for up to one year after the service; you can price those claims when this reaches 100%. Before 2026, only ambulance, equipment and supplies, and Part B drugs have prices here.`,
    );
    TestBed.resetTestingModule();
    const three = await shown({
      done: 35,
      total: 35,
      percent: 100,
      earlierYears: [2025, 2024, 2023],
    });
    expect(three.textContent).toContain('Now loading 2023, 2024, and 2025');
  });

  it('gives the time left in whole minutes [ADM-10]', () => {
    expect(timeLeft(null)).toBe('Working out the time left…');
    expect(timeLeft(1)).toBe('About a minute left');
    expect(timeLeft(12)).toBe('About 12 minutes left');
  });
});
