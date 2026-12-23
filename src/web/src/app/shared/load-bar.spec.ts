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
    expect(page.textContent).toContain('The first prices are ready in about 3 minutes.');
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

  it('never says ready when a service cannot be priced [ADM-10] [ENG-14]', async () => {
    const page = await shown({
      done: 35,
      total: 35,
      percent: 100,
      checking: true,
      systems: [
        { system: 'asc', state: 'missing', minutesLeft: null },
        { system: 'anesthesia', state: 'missing', minutesLeft: null },
      ],
    });
    expect(page.querySelector('h2')?.textContent).toBe(
      'Some of Medicare’s prices are not in use yet',
    );
    expect(page.textContent).toContain('files they need are not in use');
    expect(page.textContent).not.toContain('prices are ready');
    expect(page.querySelector('a')?.getAttribute('href')).toBe('/admin/releases');
  });

  it('counts the services that cannot be priced when they are many, and names them on request [ADM-10]', async () => {
    const page = await shown({
      done: 35,
      total: 35,
      percent: 100,
      checking: true,
      systems: ['asc', 'anesthesia', 'opps'].map((system) => ({
        system,
        state: 'missing',
        minutesLeft: null,
      })),
    });
    expect(page.textContent).toContain('3 kinds of service cannot be priced for today yet');
    expect(page.querySelector('summary')?.textContent).toBe('Which ones');
    expect(page.querySelector('details')?.textContent).toContain('Anesthesia');
  });

  it('says it is starting, then that it is done [ADM-10]', async () => {
    expect((await shown({})).textContent).toContain('Connecting to Medicare’s website');
    TestBed.resetTestingModule();
    const ended = await shown({ done: 35, total: 35, percent: 100, checking: true });
    expect(ended.textContent).toContain('You can price claims now.');
    expect(ended.querySelector('progress')).toBeNull();
  });

  it('gives the time left in whole minutes [ADM-10]', () => {
    expect(timeLeft(null)).toBe('Working out the time left…');
    expect(timeLeft(1)).toBe('About a minute left');
    expect(timeLeft(12)).toBe('About 12 minutes left');
  });
});
