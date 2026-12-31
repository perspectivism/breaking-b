import type { Schemas } from '../api/api';
import { meaningText } from './meaning-state';

const state = (part: Partial<Schemas['MeaningState']>): Schemas['MeaningState'] => ({
  state: 'ready',
  percent: null,
  minutesLeft: null,
  problem: null,
  usable: false,
  ...part,
});

describe('meaningText', () => {
  it('says how far it is and what search does until then', () => {
    expect(meaningText(state({ state: 'starting' }))).toBe(
      'starting. This can take a few minutes. Until it is ready, search matches codes and words.',
    );
    expect(meaningText(state({ state: 'preparing', percent: 42, minutesLeft: 5 }))).toBe(
      'getting ready, 42% done, about 5 minutes left. Until it is ready, search matches codes and words.',
    );
    expect(
      meaningText(state({ state: 'updating', percent: 90, minutesLeft: 1, usable: true })),
    ).toBe('ready. Adding new texts, 90% done, about 1 minute left.');
    expect(meaningText(state({ state: 'preparing', percent: 0 }))).toContain('0% done. Until');
    expect(meaningText(state({ state: 'ready', usable: true }))).toBe('ready.');
    expect(meaningText(state({ state: 'off' }))).toBe('');
    expect(meaningText(state({ state: 'empty' }))).toBe(
      'nothing to prepare yet. It starts once codes or documents have loaded.',
    );
  });

  it('says why it stopped and whether search still uses it', () => {
    const problem = 'Synthetic reason.';
    expect(meaningText(state({ state: 'stopped', percent: 42, problem }))).toBe(
      'stopped at 42%. Synthetic reason. Until it is ready, search matches codes and words.',
    );
    expect(meaningText(state({ state: 'stopped', problem, usable: true }))).toBe(
      'stopped. Synthetic reason. Search still uses what was prepared before.',
    );
  });
});
