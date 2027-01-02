import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import { Api, type Schemas } from '../api/api';
import { Loads } from '../core/loads';
import {
  denialOf,
  type Line,
  type NoAmount,
  rateName,
  systemName,
  whyNoAmount,
} from '../results/view';
import { payeeOf } from '../results/step-links';
import { type LineDraft, type Worksheet, matches, problems, request, wholeDate } from './model';
import { inputShapes } from '../core/input-shapes';
import { WorksheetStore } from './worksheet-store';

/** One rate of a line: more than one where the setting, the clinician or the payment system decides. */
export interface Rate {
  /** What it applies to, such as "Office"; empty when the line has one rate. */
  readonly label: string;
  readonly value: string;
  /** The highest, where one payment system has more rates than a line has room for: the estimate has each. */
  readonly to?: string;
}

/** A line's rates, as far as it shows them. */
export interface Rates {
  readonly kind: 'rates';
  readonly rates: readonly Rate[];
  /** Every rate is the national one; where only some are, each of those says so. */
  readonly national: boolean;
  /** What another fee schedule's part or the claim still needs, such as "Ambulatory surgical center: needs a location". */
  readonly lacks: readonly string[];
  /** Why Medicare denies a part of the line, such as the clinician's, while it pays the other (PS-04). */
  readonly denials?: readonly string[];
  /** The parts Medicare pays nothing more for, such as "Hospital outpatient department: not paid separately" (PS-04). */
  readonly unpaid?: readonly string[];
}

/** What a line shows of Medicare's rate before the claim is priced (WS-08). */
export type LineRate =
  | {
      readonly kind: 'loading';
      /** The rates of the same code before the last change, shown dimmed so that nothing moves meanwhile. */
      readonly before: Rates | null;
      /** Whether a rate is on its way; false while an answer about the claim or the line is not whole, so none is asked for. */
      readonly asking: boolean;
      /** The line itself is not whole, such as a modifier half typed. */
      readonly typing?: boolean;
    }
  | Rates
  | {
      readonly kind: 'none';
      readonly text: string;
      /** The reason in a few words, as the estimate gives it: whether it can be corrected or Medicare does not pay (RES-04). */
      readonly why?: NoAmount;
      /** Its files are still coming in, so there is no saying yet that it has no rate (ENG-14). */
      readonly waiting?: boolean;
      /** Medicare denies the line, such as for too many units, so its fee schedule amount is not what it pays. */
      readonly denied?: boolean;
      /** The line was changed since, and what Medicare says of it now is on its way: shown dimmed. */
      readonly asking?: boolean;
    }
  | { readonly kind: 'failed' };

/** A line's rate, with the line and the claim's settings it was asked for. */
interface Answer {
  readonly line: string;
  readonly settings: string;
  /** The settings but for the clinician's percentage. */
  readonly claim: string;
  readonly code: string;
  readonly rate: LineRate;
}

/** How long after the last keystroke rates are asked for, in milliseconds. */
const pause = 350;
/** The most rates of one payment system a line shows, which it keeps room for; more show as their range. */
const most = 2;

/** The reason that is no answer yet: Medicare's files for it are still coming in (ENG-14). */
export const stillLoading = 'still_loading';
/** How soon rates that wait for files are asked for again, in milliseconds. */
const again = 6000;

/** What a line says instead of a rate while its files load, never that it has none. */
const loadingText =
  'Still loading Medicare’s files for this code. Its rate appears here when they are ready.';

/** Why Medicare denies a line or a part of it, also while a change is being checked. */
export function denialsOf(rate: LineRate | null | undefined): readonly string[] {
  switch (rate?.kind) {
    case 'none':
      return rate.denied && rate.text !== '' ? [rate.text] : [];
    case 'rates':
      return rate.denials ?? [];
    case 'loading':
      return rate.before?.denials ?? [];
    default:
      return [];
  }
}

/**
 * What prices still wait for, empty when nothing: what the first line that waits says of itself, since the note for the
 * whole answer names every file any line could need.
 */
export function waitText(response: Pick<Schemas['PriceResponse'], 'lines' | 'notes'>): string {
  const note = response.notes.find((n) => n.reason === stillLoading);
  if (!note) {
    return '';
  }
  const own = response.lines
    .flatMap((l) => [
      l.unavailable,
      ...l.estimates.flatMap((e) => Object.values(e.amounts).map((a) => a.reason)),
    ])
    .find((r) => r?.reason === stillLoading);
  return own?.text ?? note.text;
}

/** A line's rates in a price response: its fee schedule amounts, each value once. */
export function ratesOf(line: Line): LineRate {
  const amounts = line.estimates.map((estimate) => ({
    estimate,
    amount: new Map(Object.entries(estimate.amounts)).get('feeSchedule'),
  }));
  const all = amounts.flatMap(({ estimate, amount }) =>
    amount?.value ? [{ estimate, value: amount.value }] : [],
  );
  if (all.length === 0) {
    const reasons = [line.unavailable?.reason, ...amounts.map((a) => a.amount?.reason?.reason)];
    if (reasons.includes(stillLoading)) {
      return { kind: 'none', text: loadingText, waiting: true };
    }
    const why = amounts.map((a) => a.amount?.reason?.text).find((t) => t);
    return {
      kind: 'none',
      text: line.unavailable?.text ?? why ?? '',
      why: whyNoAmount(line, line.estimates.at(0)),
    };
  }
  const denied = all.flatMap(({ estimate }) => {
    const text = denialOf(estimate);
    return text === null ? [] : [{ payee: payeeOf(estimate), text }];
  });
  const whose = ({ payee, text }: (typeof denied)[number]) =>
    payee ? `Medicare pays the ${payee} nothing for this line. ${text}` : text;
  if (denied.length === all.length) {
    const reasons = [...new Set(denied.map((d) => d.text))];
    return {
      kind: 'none',
      text: reasons.length === 1 ? reasons[0] : [...new Set(denied.map(whose))].join(' '),
      denied: true,
    };
  }
  // The rate of a part that is denied is not what Medicare pays for it: the part that is paid keeps its own.
  const kept = all.filter(({ estimate }) => denialOf(estimate) === null);
  // Nor is a rate Medicare pays nothing of for another reason: a rental that has ended, or a service packaged into another.
  const paysNothing = ({ estimate }: (typeof all)[number]) => {
    const { allowed, medicarePayment } = estimate.amounts as Partial<
      Line['estimates'][number]['amounts']
    >;
    return allowed?.status === 'unavailable' && Number(medicarePayment?.value ?? 1) === 0;
  };
  const found = kept.filter((o) => !paysNothing(o));
  const unpaid = kept.filter(paysNothing);
  const unsaid = amounts.filter((a) => !a.amount?.value).map((a) => whyNoAmount(line, a.estimate));
  if (found.length === 0 && denied.length === 0 && !unsaid.some((why) => why.mark === 'caution')) {
    return {
      kind: 'none',
      text: unpaid[0].estimate.amounts['allowed'].reason?.text ?? '',
      why: whyNoAmount(line, unpaid[0].estimate),
    };
  }
  const isNational = (e: Line['estimates'][number]) => e.facts.geographicBasis === 'national';
  const national = found.length > 0 && found.every((o) => isNational(o.estimate));
  // One fee schedule can pay a hospital and the clinician a part each (PS-04).
  const key = (e: Line['estimates'][number]) => `${e.paymentSystem}|${e.payee ?? ''}`;
  const systems = [...new Set(found.map((o) => key(o.estimate)))];
  const rates = systems.flatMap((paid): Rate[] => {
    const own = found.filter((o) => key(o.estimate) === paid);
    const system = own[0].estimate.paymentSystem;
    const payee = payeeOf(own[0].estimate);
    const shared = all.some((o) => o.estimate.paymentSystem === system && key(o.estimate) !== paid);
    const values = [...new Set(own.map((o) => o.value))];
    const name = (...parts: string[]) =>
      [
        systems.length > 1 || unpaid.length > 0 ? systemName(system) : '',
        (shared || denied.length > 0) && payee ? `paid to the ${payee}` : '',
        ...parts,
        !national && own.every((o) => isNational(o.estimate)) ? 'national rate' : '',
      ]
        .filter((t) => t !== '')
        .join(', ');
    // Both rates of the only payment system, each with what it applies to; else each system's rate, or its lowest and highest.
    if (systems.length === 1 && values.length === most) {
      const each = values.map((value) => own.find((o) => o.value === value)?.estimate);
      // What both share says nothing about which is which, and a phone has no room for it.
      const same = (part: (e: (typeof each)[number]) => unknown) => part(each[0]) === part(each[1]);
      const byStatus = same((e) => e?.setting) && !same((e) => e?.qpStatus);
      return values.map((value, i) => ({
        label: name(
          byStatus
            ? each[i]?.qpStatus === 'qp'
              ? 'APM participant'
              : 'Other clinician'
            : rateName(each[i]?.setting, same((e) => e?.qpStatus) ? null : each[i]?.qpStatus),
        ),
        value,
      }));
    }
    const [low, ...higher] = [...values].sort((x, y) => Number(x) - Number(y));
    return [
      { label: name(), value: low, ...(higher.length ? { to: higher[higher.length - 1] } : {}) },
    ];
  });
  // Someone else's part that lacks an answer is named, or the rate shown would pass for all of it (PS-04).
  const lacks = new Set(
    amounts
      .filter((a) => !a.amount?.value && !systems.includes(key(a.estimate)))
      .flatMap(({ estimate }) => {
        const why = whyNoAmount(line, estimate);
        return why.mark === 'caution'
          ? [
              `${systemName(estimate.paymentSystem)}: ${why.text.charAt(0).toLowerCase()}${why.text.slice(1)}`,
            ]
          : [];
      }),
  );
  // An add-on code alone: the rate is right, but Medicare pays it only beside its primary code (ENG-10).
  if (
    found.some(({ estimate }) =>
      estimate.attention.some((a) => a.reason === 'add_on_without_primary'),
    )
  ) {
    lacks.add('Paid only with a primary code');
  }
  // A supply whose claim gives a first and a last date: its unit limit is for each day between them.
  if (
    found.some(({ estimate }) => estimate.attention.some((a) => a.reason === 'mue_days_needed'))
  ) {
    lacks.add('Paid only with a first and last date');
  }
  const denials = [...new Set(denied.map(whose))];
  const nothing = [
    ...new Set(
      unpaid.map(({ estimate }) => {
        const { text } = whyNoAmount(line, estimate);
        return `${systemName(estimate.paymentSystem)}: ${text.charAt(0).toLowerCase()}${text.slice(1)}`;
      }),
    ),
  ];
  return {
    kind: 'rates',
    national,
    rates,
    lacks: [...lacks],
    ...(denials.length > 0 ? { denials } : {}),
    ...(nothing.length > 0 ? { unpaid: nothing } : {}),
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
  private readonly answers = signal<ReadonlyMap<string, Answer>>(new Map());
  /** Medicare's files the lines' claim still waits for, in a sentence; empty when it waits for none (ENG-14). */
  readonly waitsFor = signal('');
  /** Whether the worksheet is on screen: rates are asked for only while someone can see them. */
  readonly shown = signal(false);
  private readonly tries = signal(0);
  /** Moves on whenever rates are asked for again because files came in or may have. */
  readonly tried = computed(() => this.tries() + this.loads.loaded());
  private readonly asked = computed(() => {
    const ws = this.store.worksheet();
    // The charge changes what Medicare pays, never its rate, so typing it asks nothing.
    const lines = asLines(ws)
      // Price claim asks for a ZIP code first; until then a line without one has no rate of its own to show.
      .filter((l) => !(this.store.wantsZip() && l.zip.trim() === ''))
      .filter(() => this.store.unknownPlace() === null);
    const body = request({ ...ws, lines, deductible: {} });
    const asks = { ...body.body, include: [] };
    return {
      claim: claimOf(asks),
      ids: body.ids,
      body: asks,
      settings: JSON.stringify(asks.settings),
      loaded: this.loads.loaded(),
    };
  });

  constructor() {
    // Why a line has no rate, said for other answers about the claim, goes for good once nothing can be asked: it does not
    // come back for the moment between the last keystroke and the answer.
    effect(() => {
      const asks = this.unfinished();
      const answers = untracked(this.answers);
      const outdated = [...asks].filter(([key, a]) => {
        const answer = answers.get(key);
        return answer?.rate.kind === 'none' && !stillOf(answer, a);
      });
      if (outdated.length > 0) {
        const keys = new Set(outdated.map(([key]) => key));
        this.answers.set(new Map([...answers].filter(([key]) => !keys.has(key))));
      }
    });
    let last = '';
    effect((cleanup) => {
      if (!this.shown()) {
        // Rates that wait for files are asked for again when the worksheet comes back.
        last = untracked(this.waitsFor) === '' ? last : '';
        return;
      }
      const { ids, body, loaded } = this.asked();
      const text = JSON.stringify(body) + String(loaded) + String(this.tries());
      if (!body.lines?.length) {
        this.waitsFor.set('');
        return;
      }
      if (text === last) {
        return;
      }
      const wants = untracked(() => this.signatures());
      const asking = (key: string) => wants.get(key) ?? { line: '', settings: '', claim: '' };
      // Asked again by itself while files come in, so the rate and Price claim are there as soon as they can be.
      const wait = (what: string): void => {
        this.waitsFor.set(what);
        if (what !== '') {
          askAgain();
        }
      };
      const askAgain = (): void => {
        const next = setTimeout(() => {
          this.tries.update((n) => n + 1);
        }, again);
        stop = () => {
          clearTimeout(next);
        };
      };
      // A line the server refuses has its reason, and the others are asked for without it.
      const send = (
        lines: readonly Schemas['LineBody'][],
        refused: ReadonlyMap<string, LineRate>,
      ): void => {
        const subscription = this.api.previewPrice({ ...body, lines: [...lines] }).subscribe({
          next: (response) => {
            last = text;
            wait(waitText(response));
            const byId = new Map(response.lines.map((l) => [l.input.id ?? '', l]));
            this.keep(
              new Map(
                [...ids].flatMap(([key, id]) => {
                  const line = byId.get(id);
                  const rate = refused.get(id) ?? (line ? ratesOf(line) : null);
                  return rate
                    ? [[key, { ...asking(key), code: codeOf(line, body, id), rate }] as const]
                    : [];
                }),
              ),
            );
          },
          error: (error: unknown) => {
            const wrong = refusedLines(error, lines);
            if (wrong.size > 0 && wrong.size < lines.length) {
              send(
                lines.filter((l) => !wrong.has(l.id ?? '')),
                new Map([...refused, ...wrong]),
              );
              return;
            }
            // An input the server refuses says why. Any other failure says the rate could not be read, never that
            // there is none, and is asked again until it is.
            const why = refusal(error);
            const rate: LineRate =
              why === null ? { kind: 'failed' } : { kind: 'none', text: why, why: toCheck };
            wait('');
            last = rate.kind === 'none' ? text : '';
            if (rate.kind === 'failed') {
              askAgain();
            }
            this.keep(
              new Map(
                [...ids].map(([key, id]) => [
                  key,
                  {
                    ...asking(key),
                    code: codeOf(undefined, body, id),
                    rate: refused.get(id) ?? wrong.get(id) ?? rate,
                  },
                ]),
              ),
            );
          },
        });
        stop = () => {
          subscription.unsubscribe();
        };
      };
      const timer = setTimeout(() => {
        send(body.lines ?? [], new Map());
      }, pause);
      let stop = (): void => {
        clearTimeout(timer);
      };
      cleanup(() => {
        stop();
      });
    });
  }

  /** The rates of the estimate just priced, for lines whose own request failed: Price claim tried again, as it said. */
  private readonly pricedRates = computed(() => {
    const priced = this.store.current() ? this.store.priced() : null;
    if (priced?.outcome.kind !== 'priced') {
      return new Map<string, LineRate>();
    }
    const lines = new Map(priced.outcome.result.lines.map((l) => [l.id, l]));
    return new Map(
      [...priced.ids].flatMap(([key, id]) => {
        const line = lines.get(id);
        return line ? [[key, ratesOf(line)] as const] : [];
      }),
    );
  });

  /** What each line is asked for, to tell an answer for the line as it was from one for the line as it is. */
  private readonly signatures = computed(() => {
    const { ids, body, settings, claim, loaded } = this.asked();
    const lines = new Map((body.lines ?? []).map((l) => [l.id ?? '', l]));
    return new Map(
      [...ids].map(([key, id]) => {
        const line = { ...lines.get(id), id: '' };
        return [key, { line: JSON.stringify(line) + String(loaded), settings, claim }];
      }),
    );
  });

  /** What each line would be asked for but for the clinician's percentage, while that is not whole. */
  private readonly unfinished = computed(() => {
    const ws = this.store.worksheet();
    if (!problems({ ...ws, lines: [], deductible: {} }).some((p) => p.field === 'mipsPercent')) {
      return new Map<string, Unfinished>();
    }
    const whole = { ...ws, mipsPercent: '' };
    const { ids, body } = request({ ...whole, lines: asLines(whole), deductible: {} });
    const byId = new Map((body.lines ?? []).map((l) => [l.id ?? '', l]));
    return new Map(
      [...ids].map(([key, id]) => [
        key,
        {
          line: JSON.stringify({ ...byId.get(id), id: '' }) + String(this.loads.loaded()),
          claim: claimOf(body),
        },
      ]),
    );
  });

  /** The lines whose rate is still to come, or that are not whole, so that nothing is asked for them. */
  readonly pending = computed((): ReadonlySet<string> => {
    const ws = this.store.worksheet();
    const asked = this.signatures();
    const answers = this.answers();
    return new Set(
      ws.lines
        .filter((line) => {
          const now = asked.get(line.key);
          const answer = answers.get(line.key);
          return now
            ? answer?.line !== now.line || answer.settings !== now.settings
            : problems({ ...ws, lines: [line], deductible: {} }).length > 0;
        })
        .map((l) => l.key),
    );
  });

  /**
   * Takes the answers of the lines asked about. A line that is not whole now was not one of them, and keeps its last
   * until it is.
   */
  private keep(found: ReadonlyMap<string, Answer>): void {
    const lines = new Set(untracked(this.store.worksheet).lines.map((l) => l.key));
    this.answers.update(
      (before) => new Map([...[...before].filter(([key]) => lines.has(key)), ...found]),
    );
  }

  /** Each line's rate by key; a line that cannot be asked about yet has its last, or none. */
  readonly rates = computed((): ReadonlyMap<string, LineRate> => {
    const answers = this.answers();
    const codes = new Map(
      this.store.worksheet().lines.map((l) => [l.key, l.code.trim().toUpperCase()]),
    );
    // Why a line has no rate stands while something else is typed, such as the clinician's percentage: only the line itself
    // or newly loaded files change it, so nothing moves meanwhile (DSN-09).
    const stands = (key: string, line: string): boolean => {
      const answer = answers.get(key);
      return answer?.rate.kind === 'none' && !answer.rate.waiting && answer.line === line;
    };
    // Nothing is asked while one of the claim's answers is typed, so what was said stands only for the claim as it was: a rate
    // is dimmed.
    const unfinished = [...this.unfinished()].flatMap(([key, asks]): [string, LineRate][] => {
      const answer = answers.get(key);
      if (!answer || !stillOf(answer, asks)) {
        return [];
      }
      return [
        [
          key,
          answer.rate.kind === 'rates'
            ? { kind: 'loading', before: answer.rate, asking: false }
            : answer.rate,
        ],
      ];
    });
    // Nor is a line asked about while something on it is half typed, such as a modifier: the rate of its code stands dimmed,
    // and so does why it has none, so the line keeps its height (DSN-09).
    const typing = [...codes].flatMap(([key, code]): [string, LineRate][] => {
      const answer = answers.get(key);
      return answer?.code !== code || code === ''
        ? []
        : answer.rate.kind === 'rates'
          ? [[key, { kind: 'loading', before: answer.rate, asking: false, typing: true }]]
          : answer.rate.kind === 'none'
            ? [[key, answer.rate]]
            : [];
    });
    return new Map<string, LineRate>([
      ...typing,
      ...unfinished,
      ...[...this.signatures()].map(([key, asked]): [string, LineRate] => {
        const answer = answers.get(key);
        if (
          answer &&
          (stands(key, asked.line) ||
            (answer.line === asked.line && answer.settings === asked.settings))
        ) {
          return [
            key,
            answer.rate.kind === 'failed'
              ? (this.pricedRates().get(key) ?? answer.rate)
              : answer.rate,
          ];
        }
        const same = answer && answer.code !== '' && answer.code === codes.get(key);
        // Why the code has no rate stands too until the answer is there, so the line is not short for a moment.
        if (same && answer.rate.kind === 'none') {
          return [key, answer.rate.denied ? { ...answer.rate, asking: true } : answer.rate];
        }
        const before = same && answer.rate.kind === 'rates' ? answer.rate : null;
        return [key, { kind: 'loading', before, asking: true }];
      }),
    ]);
  });
}

/** A line's request while the clinician's percentage is not whole. */
type Unfinished = Pick<Answer, 'line' | 'claim'>;

/** Whether an answer was for the line and the claim as they are, but for the answer that is not whole. */
function stillOf(answer: Answer, asks: Unfinished): boolean {
  return answer.line === asks.line && answer.claim === asks.claim;
}

/** What a claim's answers say but for the clinician's percentage. */
function claimOf(body: Schemas['PriceRequestBody']): string {
  return JSON.stringify({ ...body.settings, mipsPercent: undefined });
}

/** The lines that can be priced as they stand, with what decides Medicare's rate and nothing else. */
function asLines(ws: Worksheet): LineDraft[] {
  return ws.lines
    .map((l): LineDraft => ({
      ...l,
      charge: '',
      suppliedRate: '',
      rateSystem: '',
      rateFinding: '',
    }))
    .filter((l) => ready(ws, l));
}

/** The code a line was asked about with, whether it has a rate or is refused. */
function codeOf(
  line: Line | undefined,
  body: Pick<Schemas['PriceRequestBody'], 'lines'>,
  id: string,
): string {
  return (line?.input ?? body.lines?.find((l) => l.id === id))?.code?.toUpperCase() ?? '';
}

/** Why the server gives no rate: an input is refused (400), with its first reason. */
export function refusal(error: unknown): string | null {
  if (!(error instanceof HttpErrorResponse)) {
    return null;
  }
  const body = error.error as { errors?: unknown } | null;
  const first: unknown = error.status === 400 ? Object.values(body?.errors ?? {}).flat()[0] : null;
  // The first field refused, with its message.
  const message: unknown =
    typeof first === 'object' && first !== null && 'message' in first ? first.message : first;
  return typeof message === 'string' ? message : null;
}

/** An input the server refuses is the person's to correct; what its message says stands under the line. */
const toCheck: NoAmount = { text: 'Check the line', mark: 'caution' };

/** The lines a refused request (400) names, by ID, each with its first reason. */
function refusedLines(
  error: unknown,
  lines: readonly Schemas['LineBody'][],
): ReadonlyMap<string, LineRate> {
  const refused = new Map<string, LineRate>();
  const errors: unknown =
    error instanceof HttpErrorResponse && error.status === 400
      ? (error.error as { errors?: unknown } | null)?.errors
      : null;
  for (const { field, message } of (Array.isArray(errors) ? errors : []) as Partial<
    Record<'field' | 'message', unknown>
  >[]) {
    const index = /^lines\[(\d+)\]/.exec(String(field))?.[1];
    const id = index === undefined ? undefined : lines.at(Number(index))?.id;
    if (id && typeof message === 'string' && !refused.has(id)) {
      refused.set(id, { kind: 'none', text: message, why: toCheck });
    }
  }
  return refused;
}

/** Whether a line can be priced as it stands: its code and date are whole, and nothing on it is wrong. */
function ready(ws: Worksheet, line: LineDraft): boolean {
  return (
    matches(inputShapes.code, line.code) &&
    wholeDate(line.dateOfService) &&
    problems({ ...ws, lines: [line], deductible: {} }).length === 0
  );
}
