import type { Schemas } from '../api/api';
import {
  aiAnswer,
  filesAnswer,
  heldText,
  pricingAnswer,
  problemsFirst,
  starting,
} from './status-answers';

// Synthetic: only what each answer reads.
const system = (name: string, from: string, to: string) => ({
  system: name,
  datasets: [],
  spans: from ? [{ from, to }] : [],
});
const status = (part: object) =>
  ({
    dataRead: true,
    findings: [],
    onHold: [],
    datasets: { items: [] },
    ...part,
  }) as unknown as Schemas['AdminStatus'];

describe('the closed rows of the Status page', () => {
  it('count the price lists with prices for today and name the few without [ADM-06]', () => {
    const ready = system('a', '2026-01-01', '2026-12-31');
    const name = (s: string) => s.toUpperCase();
    const answer = (...systems: object[]) =>
      pricingAnswer(status({ availablePricingDates: systems }), '2026-05-01', name).text;
    expect(answer(ready, ready)).toBe('All 2 Medicare price lists have prices for today.');
    expect(answer(ready, system('b', '2025-01-01', '2025-12-31'))).toBe(
      '1 of 2 Medicare price lists has prices for today. Not yet: B.',
    );
    expect(answer(ready, ...['b', 'c', 'd', 'e'].map((s) => system(s, '', '')))).toBe(
      '1 of 5 Medicare price lists has prices for today.',
    );
  });

  it('say that the server is starting, never that it has none [ADM-06]', () => {
    const read = status({ dataRead: false, availablePricingDates: [], findings: [{}] });
    expect(pricingAnswer(read, '2026-05-01', String)).toEqual({ text: starting });
    expect(filesAnswer(read)).toEqual({ text: starting });
    expect(filesAnswer(status({})).text).toBe('None are in use yet.');
  });

  it('say how many files are in use, and put those with a problem first [ADM-06]', () => {
    const item = (title: string, releases: number) => ({
      dataset: title,
      title,
      releases: Array(releases).fill({}),
    });
    const items = [item('b', 1), item('a', 1), item('z', 1)];
    expect(filesAnswer(status({ datasets: { items: items.slice(0, 2) } }))).toEqual({
      text: '2 of 2 sets of files are in use.',
    });
    // A change too small to need a decision is no warning (ADR 0060).
    const smaller = { dataset: 'a', waitsForDecision: false };
    const calm = status({ datasets: { items: items.slice(0, 2) }, findings: [smaller] });
    expect(filesAnswer(calm).problem).toBeUndefined();
    // A file on hold counts even where a newer one of its set is in use, as the warning above it does.
    const onHold = [
      { dataset: 'z', release: '2025 z', waitsForLicense: false },
      { dataset: 'b', release: 'b1', waitsForLicense: false },
      { dataset: 'b', release: 'b2', waitsForLicense: true },
    ];
    const troubled = status({
      datasets: { items },
      onHold,
      findings: [smaller, { dataset: 'b', waitsForDecision: true }],
    });
    expect(filesAnswer(troubled)).toEqual({
      text: '3 of 3 sets of files are in use.',
      problem: '2 on hold, 1 waiting for a license',
    });
    expect(['a', 'b', 'z'].map((d) => heldText(troubled, d))).toEqual([
      null,
      '2 files on hold',
      'On hold: 2025 z',
    ]);
    expect(problemsFirst(troubled).map((d) => d.title)).toEqual(['b', 'z', 'a']);
  });

  it('say what AI needs only while it is on [ADM-06]', () => {
    const ai = (enabled: boolean, connected: boolean, state: string) =>
      aiAnswer({
        enabled,
        connected,
        webLookup: false,
        models: [],
        signedIn: { state },
      } as unknown as Schemas['AiState']);
    expect(ai(false, false, 'unknown').problem).toBeUndefined();
    expect(ai(false, false, 'unknown').text).toBe('Off. Pricing and search work without it.');
    expect(ai(false, true, 'matches')).toEqual({ text: 'Off. Ready to turn on.' });
    expect(ai(true, false, 'unknown').problem).toBe('No Foundry resource is connected');
    expect(ai(true, true, 'signedOut').problem).toBe('Sign in to Foundry again');
    expect(ai(true, true, 'matches')).toEqual({ text: 'On; web lookup off.' });
  });
});
