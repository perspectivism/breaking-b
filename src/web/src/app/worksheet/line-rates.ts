import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import { Api } from '../api/api';
import { Loads } from '../core/loads';
import { type Line, qpStatusName, settingName, systemName } from '../results/view';
import { type LineDraft, type Worksheet, matches, problems, request } from './model';
import { inputShapes } from '../core/input-shapes';
import { WorksheetStore } from './worksheet-store';

/** One rate of a line: more than one where the setting, the clinician or the payment system decides. */
export interface Rate {
  /** What it applies to, such as "Office"; empty when the line has one rate. */
  readonly label: string;
  readonly value: string;
}

/** What a line shows of Medicare's rate before the claim is priced (WS-08). */
export type LineRate =
  | { readonly kind: 'loading' }
  | { readonly kind: 'rates'; readonly rates: readonly Rate[]; readonly national: boolean }
  | { readonly kind: 'none'; readonly text: string }
  | { readonly kind: 'failed' };

/** How long after the last keystroke rates are asked for, in milliseconds. */
const pause = 350;
/** The most rates a line shows; the estimate has them all. */
const most = 3;

/** A line's rates in a price response: its fee schedule amounts, each value once. */
export function ratesOf(line: Line): LineRate {
  const amounts = line.estimates.map((estimate) => ({
    estimate,
    amount: new Map(Object.entries(estimate.amounts)).get('feeSchedule'),
  }));
  const found = amounts.flatMap(({ estimate, amount }) =>
    amount?.value ? [{ estimate, value: amount.value }] : [],
  );
  if (found.length === 0) {
    const why = amounts.map((a) => a.amount?.reason?.text).find((t) => t);
    return { kind: 'none', text: line.unavailable?.text ?? why ?? '' };
  }
  const national = found.some((o) => o.estimate.facts.geographicBasis === 'national');
  const systems = new Set(found.map((o) => o.estimate.paymentSystem)).size > 1;
  const rates = new Map<string, Rate>();
  for (const { estimate: e, value } of found) {
    const label = [
      systems ? systemName(e.paymentSystem) : '',
      e.setting ? settingName(e.setting) : '',
      e.qpStatus ? qpStatusName(e.qpStatus) : '',
    ]
      .filter((t) => t !== '')
      .join(', ');
    if (![...rates.values()].some((r) => r.value === value)) {
      rates.set(label + value, { label, value });
    }
  }
  const all = [...rates.values()];
  return {
    kind: 'rates',
    national,
    rates: all.length === 1 ? [{ label: '', value: all[0].value }] : all.slice(0, most),
  };
}

/**
 * Medicare's rate on each line as the person types (WS-08): the lines that can be priced as they stand go to the
 * pricing engine together, a moment after the last change, so a line's rate is the one its estimate will use. Nothing
 * here is the claim's estimate: Price gives that, with its totals, who pays and the math.
 */
@Injectable({ providedIn: 'root' })
export class LineRates {
  private readonly api = inject(Api);
  private readonly store = inject(WorksheetStore);
  private readonly loads = inject(Loads);
  /** By line key, with what it was asked for: a line changed since shows none until its answer comes. */
  private readonly answers = signal<ReadonlyMap<string, { asked: string; rate: LineRate }>>(
    new Map(),
  );
  private readonly asked = computed(() => {
    const ws = this.store.worksheet();
    // The charge changes what Medicare pays, never its rate, so typing it asks nothing.
    const lines = ws.lines
      .map((l): LineDraft => ({
        ...l,
        charge: '',
        suppliedRate: '',
        rateSystem: '',
        rateFinding: '',
      }))
      .filter((l) => ready(ws, l));
    const body = request({ ...ws, lines, deductible: {} });
    const asks = { ...body.body, include: [] };
    return {
      ids: body.ids,
      body: asks,
      settings: JSON.stringify(asks.settings),
      loaded: this.loads.loaded(),
    };
  });

  constructor() {
    let last = '';
    effect((cleanup) => {
      const { ids, body, loaded } = this.asked();
      const text = JSON.stringify(body) + String(loaded);
      if (text === last || !body.lines?.length) {
        return;
      }
      const wants = untracked(() => this.signatures());
      const timer = setTimeout(() => {
        const subscription = this.api.previewPrice(body).subscribe({
          next: (response) => {
            last = text;
            const byId = new Map(response.lines.map((l) => [l.input.id ?? '', l]));
            this.answers.set(
              new Map(
                [...ids].flatMap(([key, id]) => {
                  const line = byId.get(id);
                  return line
                    ? [[key, { asked: wants.get(key) ?? '', rate: ratesOf(line) }] as const]
                    : [];
                }),
              ),
            );
          },
          error: (error: unknown) => {
            // A single line with no price says why (RES-04). Any other failure says the rate
            // could not be read, never that there is none; the next change asks again.
            const body =
              error instanceof HttpErrorResponse && error.status === 422
                ? (error.error as { detail?: unknown } | null)
                : null;
            const rate: LineRate =
              typeof body?.detail === 'string'
                ? { kind: 'none', text: body.detail }
                : { kind: 'failed' };
            last = rate.kind === 'none' ? text : '';
            this.answers.set(
              new Map([...ids.keys()].map((key) => [key, { asked: wants.get(key) ?? '', rate }])),
            );
          },
        });
        stop = () => {
          subscription.unsubscribe();
        };
      }, pause);
      let stop = (): void => {
        clearTimeout(timer);
      };
      cleanup(() => {
        stop();
      });
    });
  }

  /** What each line is asked for, to tell an answer for the line as it was from one for the line as it is. */
  private readonly signatures = computed(() => {
    const { ids, body, settings, loaded } = this.asked();
    const lines = new Map((body.lines ?? []).map((l) => [l.id ?? '', l]));
    return new Map(
      [...ids].map(([key, id]) => {
        const line = { ...lines.get(id), id: '' };
        return [key, JSON.stringify(line) + settings + String(loaded)];
      }),
    );
  });

  /** Each line's rate by key; a line that cannot be asked about yet has none. */
  readonly rates = computed((): ReadonlyMap<string, LineRate> => {
    const answers = this.answers();
    return new Map(
      [...this.signatures()].map(([key, asked]) => {
        const answer = answers.get(key);
        return [key, answer?.asked === asked ? answer.rate : { kind: 'loading' }];
      }),
    );
  });
}

/** Whether a line can be priced as it stands: its code and date are whole, and nothing on it is wrong. */
function ready(ws: Worksheet, line: LineDraft): boolean {
  return (
    matches(inputShapes.code, line.code) &&
    /^\d{4}-\d{2}-\d{2}$/.test(line.dateOfService) &&
    problems({ ...ws, lines: [line], deductible: {} }).length === 0
  );
}
