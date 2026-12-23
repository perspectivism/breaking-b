import type { Line } from '../results/view';
import { ratesOf } from './line-rates';

/** A synthetic line result: only what a rate reads of it. */
function line(
  estimates: readonly {
    readonly value: string | null;
    readonly setting?: string;
    readonly basis?: string;
    readonly why?: string;
  }[],
  unavailable?: string,
): Line {
  return {
    estimates: estimates.map((e) => ({
      paymentSystem: 'physician-fee-schedule',
      setting: e.setting ?? null,
      facts: { geographicBasis: e.basis ?? 'local' },
      amounts: {
        feeSchedule: { value: e.value, reason: e.why ? { reason: 'x', text: e.why } : null },
      },
    })),
    unavailable: unavailable ? { reason: 'x', text: unavailable } : null,
  } as unknown as Line;
}

describe('ratesOf [WS-08]', () => {
  it('shows one rate with no label when every estimate has the same', () => {
    expect(
      ratesOf(
        line([
          { value: '10.00', setting: 'facility' },
          { value: '10.00', setting: 'nonFacility' },
        ]),
      ),
    ).toEqual({ kind: 'rates', more: 0, national: false, rates: [{ label: '', value: '10.00' }] });
  });

  it('names what each rate applies to when they differ', () => {
    const rate = ratesOf(
      line([
        { value: '8.00', setting: 'facility' },
        { value: '10.00', setting: 'nonFacility' },
      ]),
    );
    expect(rate.kind === 'rates' && rate.rates.map((r) => r.value)).toEqual(['8.00', '10.00']);
    expect(rate.kind === 'rates' && rate.rates.every((r) => r.label !== '')).toBe(true);
  });

  it('says a national rate is national, never as if it were local [WS-01]', () => {
    expect(ratesOf(line([{ value: '10.00', basis: 'national' }]))).toMatchObject({
      national: true,
    });
  });

  it('says why there is no rate, never zero', () => {
    expect(ratesOf(line([], 'Not in the code set.'))).toEqual({
      kind: 'none',
      text: 'Not in the code set.',
    });
    expect(ratesOf(line([{ value: null, why: 'Needs a ZIP code.' }]))).toEqual({
      kind: 'none',
      text: 'Needs a ZIP code.',
    });
  });
});
