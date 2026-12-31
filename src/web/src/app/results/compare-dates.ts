import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, input, signal } from '@angular/core';
import type { Subscription } from 'rxjs';
import { Api, type Schemas } from '../api/api';
import { FieldChecks } from '../shared/field-checks';
import { Status } from '../shared/status';
import { request, type Worksheet } from '../worksheet/model';
import { type Span, StepChart } from './step-chart';
import { dollars, rateName, signed, summed, systemName } from './view';

type Comparison = Schemas['ComparisonBody'];
/** What a comparison's lines and totals both say. */
type PointTotal = Pick<Schemas['PointTotal'], 'payee' | 'setting' | 'qpStatus'>;

/** Which of a comparison's estimates or totals one is: a line's, by payment system, payee and the answer it is for. */
function estimateKey(of: {
  readonly line?: string;
  readonly paymentSystem: string | null;
  readonly payee?: string | null;
  readonly setting?: string | null;
  readonly qpStatus?: string | null;
}): string {
  return [of.line, of.paymentSystem, of.payee, of.setting, of.qpStatus]
    .map((v) => v ?? '')
    .join('|');
}

/** An estimate or total that a day with one rate for every clinician has, where another day has two (ADJ-10). */
function forBoth(one: Parameters<typeof estimateKey>[0]): string {
  return estimateKey({ ...one, qpStatus: null });
}

/**
 * Each estimate or total the days have, once. A day with one rate for every clinician, as before 2026, takes no place of its
 * own beside those of a day with two rates: it is compared with each.
 */
export function kindsOf<T extends Parameters<typeof estimateKey>[0]>(all: readonly T[]): T[] {
  const split = new Set(all.filter((one) => one.qpStatus).map(forBoth));
  const kinds = new Map(
    all
      .filter((one) => one.qpStatus || !split.has(forBoth(one)))
      .map((one) => [estimateKey(one), one]),
  );
  return [...kinds.values()];
}

/** The one of a day's estimates or totals that is of a kind. */
export function ofKind<T extends Parameters<typeof estimateKey>[0]>(
  day: readonly T[],
  kind: T,
): T | undefined {
  return (
    day.find((one) => estimateKey(one) === estimateKey(kind)) ??
    day.find((one) => !one.qpStatus && estimateKey(one) === forBoth(kind))
  );
}

/** The lines with no amount on any of the days, which no chart can show. */
export function withoutEstimate(c: Pick<Comparison, 'points'>): string[] {
  const lines = c.points.flatMap((p) => p.lines);
  const some = new Set(lines.filter((l) => l.allowed !== null).map((l) => l.line));
  return [...new Set(lines.map((l) => l.line))].filter((line) => !some.has(line));
}

/**
 * Whether a payment system's total on one day can stand beside its totals on the others: every line it ever pays has its
 * amount that day. A line of another payment system, or one with no amount on any day, leaves no gap in it (DSN-08).
 */
export function comparable(
  c: Pick<Comparison, 'points'>,
  point: Schemas['ComparisonPoint'],
  total: Schemas['PointTotal'],
): boolean {
  const paid = (p: Schemas['ComparisonPoint']) =>
    p.lines
      .filter(
        (l) =>
          l.allowed !== null &&
          l.paymentSystem === total.paymentSystem &&
          (l.payee ?? null) === (total.payee ?? null),
      )
      .map((l) => l.line);
  const here = new Set(paid(point));
  const ever = c.points.flatMap(paid);
  return ever.length > 0 && ever.every((line) => here.has(line));
}

/**
 * What a payment system's chart draws for a day: its total, or where a line outside it leaves the claim without one, the sum
 * of its own lines, as the table has them (DSN-08). Null where a line it pays on another day has no amount.
 */
export function drawnAmount(
  c: Pick<Comparison, 'points'>,
  point: Schemas['ComparisonPoint'],
  total: Schemas['PointTotal'],
): string | null {
  if (!comparable(c, point, total)) {
    return null;
  }
  if (total.allowed !== null) {
    return total.allowed;
  }
  // An amount that does not depend on an answer counts for each answer, as the totals count it (ADJ-10, PS-04).
  const fits = (own: string | null | undefined, of: string | null | undefined) =>
    (own ?? null) === null || (own ?? null) === (of ?? null);
  const own = point.lines.filter(
    (l) =>
      l.allowed !== null &&
      l.paymentSystem === total.paymentSystem &&
      (l.payee ?? null) === (total.payee ?? null) &&
      fits(l.setting, total.setting) &&
      fits(l.qpStatus, total.qpStatus),
  );
  return own.length === 0 ? null : summed(own.map((l) => l.allowed));
}

type State =
  | { readonly kind: 'idle' }
  | { readonly kind: 'running' }
  | {
      readonly kind: 'done';
      readonly comparison: Comparison;
      /** Each compared line's code and modifiers, by its number. */
      readonly codes: ReadonlyMap<string, string>;
    }
  | { readonly kind: 'failed'; readonly message: string };

/**
 * What tells one of a payment system's estimates or totals from the others: who is paid, where it pays two sides of the
 * claim, and which rate it is, where a line or a total has several.
 */
export function apart(
  all: readonly PointTotal[],
  one: PointTotal,
  beside: readonly PointTotal[] = all,
): string[] {
  const own = beside.filter((o) => o.payee === one.payee);
  return [
    // Only the physician fee schedule pays two sides, and the facility it pays is a hospital (PS-04).
    all.some((o) => o.payee !== one.payee) && one.payee
      ? `paid to the ${one.payee === 'facility' ? 'hospital' : one.payee}`
      : '',
    own.length > 1 ? rateName(one.setting, one.qpStatus) : '',
  ].filter((n) => n !== '');
}

/**
 * Historical comparison (EXP-07): the last priced inputs on two dates, with the difference, the percentage change
 * and what changed; or over a date range, as a step chart per payment system (DSN-08) and a table.
 */
@Component({
  selector: 'app-compare-dates',
  imports: [Status, StepChart],
  styleUrl: './compare-dates.scss',
  template: `
    <form [class.screen-only]="comparison() === null" (submit)="$event.preventDefault(); compare()">
      <fieldset>
        <legend>Compare</legend>
        <label>
          <input
            type="radio"
            name="compare-kind"
            [checked]="kind() === 'dates'"
            (change)="kind.set('dates'); checks.typed('compare-to')"
          />
          Two dates
        </label>
        <label>
          <input
            type="radio"
            name="compare-kind"
            [checked]="kind() === 'range'"
            (change)="kind.set('range'); checks.typed('compare-to')"
          />
          Date range
        </label>
      </fieldset>
      <div class="dates">
        <div class="date-field">
          <label for="compare-from">{{ kind() === 'dates' ? 'First date' : 'From' }}</label>
          <input
            id="compare-from"
            type="date"
            [value]="from()"
            [attr.aria-invalid]="checks.error('compare-from') ? true : null"
            [attr.aria-describedby]="checks.describedBy('compare-from')"
            (input)="from.set($any($event.target).value); checks.typed('compare-from')"
            (blur)="checks.leave('compare-from')"
          />
          @if (checks.error('compare-from'); as message) {
            <p class="error" id="compare-from-error">{{ message }}</p>
          }
        </div>
        <div class="date-field">
          <label for="compare-to">{{
            kind() === 'dates' ? 'Second date' : 'To, up to ten years later'
          }}</label>
          <input
            id="compare-to"
            type="date"
            [value]="to()"
            [attr.aria-invalid]="checks.error('compare-to') ? true : null"
            [attr.aria-describedby]="checks.describedBy('compare-to')"
            (input)="to.set($any($event.target).value); checks.typed('compare-to')"
            (blur)="checks.leave('compare-to')"
          />
          @if (checks.error('compare-to'); as message) {
            <p class="error" id="compare-to-error">{{ message }}</p>
          }
        </div>
        <button type="submit" [attr.aria-disabled]="state().kind === 'running'">Compare</button>
      </div>
    </form>
    <div role="status" class="status">
      @switch (state().kind) {
        @case ('running') {
          Comparing…
        }
        @case ('failed') {
          <app-status kind="critical">{{ failure() }}</app-status>
        }
      }
    </div>
    @if (comparison(); as c) {
      @if (c.kind === 'dates') {
        <div class="scroll" tabindex="0" role="region" aria-label="Allowed amount on both dates">
          <table>
            <caption class="visually-hidden">
              Allowed amount on both dates
            </caption>
            <thead>
              <tr>
                <th scope="col">Allowed amount</th>
                @for (p of c.points; track p.from) {
                  <th scope="col" class="amount">{{ p.from }}</th>
                }
                <th scope="col" class="amount">Difference</th>
                <th scope="col" class="amount">Change</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.key) {
                <tr>
                  <th scope="row">
                    {{ row.code }} <span class="line">{{ row.rest }}</span>
                  </th>
                  @for (cell of row.cells; track $index) {
                    <td class="amount">{{ cell }}</td>
                  }
                  <td class="amount" [class.up]="row.moved > 0" [class.down]="row.moved < 0">
                    {{ row.difference }}
                  </td>
                  <td class="amount" [class.up]="row.moved > 0" [class.down]="row.moved < 0">
                    {{ row.percent }}
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        @if (changes().length > 0) {
          <h4 id="compare-changes">What changed</h4>
          <ul class="changes" aria-labelledby="compare-changes">
            @for (change of changes(); track $index) {
              <li>
                <strong>{{ codeOf(change.line) }}</strong>
                <span class="line"> line {{ change.line }}:</span> {{ change.text }}
              </li>
            }
          </ul>
        }
      } @else {
        @for (chart of charts(); track chart.label) {
          <app-step-chart [spans]="chart.spans" [label]="chart.label" />
        }
        <div
          class="scroll cards"
          [class.many]="rows().length > 4"
          tabindex="0"
          role="region"
          aria-label="Allowed amount over the range"
        >
          <table>
            <caption class="visually-hidden">
              Allowed amount over the range
            </caption>
            <thead>
              <tr>
                <th scope="col">From</th>
                <th scope="col">To</th>
                @for (row of rows(); track row.key) {
                  <th scope="col" class="amount">{{ row.code }}, {{ row.rest }}</th>
                }
                <th scope="col">Releases</th>
              </tr>
            </thead>
            <tbody>
              @for (p of c.points; track p.from; let i = $index) {
                <tr>
                  <td class="date" data-label="From">{{ p.from }}</td>
                  <td class="date" data-label="To">{{ p.to }}</td>
                  @for (row of rows(); track row.key) {
                    <td class="amount" [attr.data-label]="row.code + ', ' + row.rest">
                      {{ row.cells[i] }}
                    </td>
                  }
                  <td data-label="Releases">{{ releases(p) }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    }
  `,
})
export class CompareDates {
  /** The inputs of the estimate shown. */
  readonly worksheet = input.required<Worksheet>();

  private readonly api = inject(Api);
  private subscription: Subscription | null = null;

  protected readonly kind = signal<'dates' | 'range'>('dates');
  protected readonly from = signal('');
  protected readonly to = signal('');
  protected readonly state = signal<State>({ kind: 'idle' });
  protected readonly checks = new FieldChecks((id) =>
    id === 'compare-from'
      ? dayProblem(this.from())
      : (dayProblem(this.to()) ??
        (this.kind() === 'range' ? rangeProblem(this.from(), this.to()) : null)),
  );

  protected readonly comparison = computed(() => {
    const s = this.state();
    return s.kind === 'done' ? s.comparison : null;
  });

  protected readonly failure = computed(() => {
    const s = this.state();
    return s.kind === 'failed' ? s.message : '';
  });

  /** One row per line and payment system: its allowed amount at each point, or why there is none. */
  protected readonly rows = computed(() => {
    const c = this.comparison();
    if (!c) {
      return [];
    }
    const lines = c.points.flatMap((p) => p.lines);
    // One line can have an estimate for each payment system, each part of a test, and each answer left open (PS-04, ADJ-10).
    // A line with an estimate on one of the days only is still one row: its other days say why there is none.
    const priced = new Set(lines.filter((l) => l.paymentSystem !== null).map((l) => l.line));
    const all = kindsOf(lines.filter((l) => l.paymentSystem !== null || !priced.has(l.line))).sort(
      (a, b) => Number(a.line) - Number(b.line),
    );
    const several =
      new Set(all.map((l) => l.line)).size < all.length ||
      new Set(all.map((l) => l.payee)).size > 1;
    return all.map((k) => {
      const key = estimateKey(k);
      const difference = c.differences.find((d) => estimateKey(d) === key);
      return {
        key,
        code: this.codeOf(k.line),
        rest: [
          `line\u00a0${k.line}`,
          ...(several && k.paymentSystem ? [systemName(k.paymentSystem)] : []),
          ...apart(
            all.filter((o) => o.paymentSystem === k.paymentSystem),
            k,
            all.filter((o) => o.line === k.line && o.paymentSystem === k.paymentSystem),
          ),
        ].join(', '),
        cells: c.points.map((p) => {
          const l =
            ofKind(p.lines, k) ??
            p.lines.find((x) => x.line === k.line && x.paymentSystem === null);
          return l?.allowed
            ? dollars(l.allowed)
            : `No estimate${l?.reason ? `: ${l.reason.text}` : ''}`;
        }),
        moved: Number(difference?.difference ?? 0),
        difference: difference ? signed(difference.difference, dollars) : '',
        percent: difference?.percent ? signed(difference.percent, (size) => `${size}%`) : '',
      };
    });
  });

  /** What changed, each said once: two rates of one line share most of what they are made of. */
  protected readonly changes = computed(() => {
    const said = new Map((this.comparison()?.changes ?? []).map((c) => [`${c.line}|${c.text}`, c]));
    return [...said.values()];
  });

  /** One chart per payment system, from its totals; never two systems in one chart (DSN-08). */
  protected readonly charts = computed(() =>
    // One with nothing to draw says no more than the table.
    this.allCharts().filter((chart) => chart.spans.some((s) => s.amount !== null)),
  );

  private readonly allCharts = computed(() => {
    const c = this.comparison();
    if (!c) {
      return [];
    }
    const kinds = kindsOf(c.points.flatMap((p) => p.totals));
    const never = withoutEstimate(c);
    return kinds.map((k) => ({
      label: [
        'Allowed amount',
        systemName(k.paymentSystem),
        ...apart(
          kinds.filter((o) => o.paymentSystem === k.paymentSystem),
          k,
        ),
        ...(never.length > 0
          ? [`without line${never.length > 1 ? 's' : ''} ${never.join(' and ')}`]
          : []),
      ].join(', '),
      spans: c.points.map((p): Span => {
        const t = ofKind(p.totals, k);
        return { from: p.from, to: p.to, amount: t ? drawnAmount(c, p, t) : null };
      }),
    }));
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => this.subscription?.unsubscribe());
  }

  /** A compared line's code and modifiers. */
  protected codeOf(line: string): string {
    const s = this.state();
    return (s.kind === 'done' ? s.codes.get(line) : undefined) ?? '';
  }

  protected releases(point: Schemas['ComparisonPoint']): string {
    return [...new Set(point.lines.flatMap((l) => l.releases))].join(', ');
  }

  protected compare(): void {
    if (this.state().kind === 'running') {
      return;
    }
    if (!this.checks.all(['compare-from', 'compare-to'])) {
      return;
    }
    const from = this.from();
    const to = this.to();
    const { body } = request(this.worksheet());
    const asked: Schemas['PriceRequestBody'] = {
      ...body,
      include: [],
      ...(this.kind() === 'dates' ? { compareDates: [from, to] } : { dateRange: { from, to } }),
    };
    this.subscription?.unsubscribe();
    this.state.set({ kind: 'running' });
    this.subscription = this.api.price(asked).subscribe({
      next: (result) => {
        this.state.set(
          result.comparison
            ? {
                kind: 'done',
                comparison: result.comparison,
                codes: new Map(
                  (body.lines ?? []).map((l) => [
                    l.id ?? '',
                    [l.code, ...(l.modifiers ?? [])].join(' '),
                  ]),
                ),
              }
            : { kind: 'failed', message: 'The comparison could not be made.' },
        );
      },
      error: (error: unknown) => {
        this.state.set({ kind: 'failed', message: message(error) });
      },
    });
  }
}

const day = /^\d{4}-\d{2}-\d{2}$/;

/** The server's longest range, in days (History.LongestRange): a range spans fewer days than this. */
const longestRange = 3653;

function dayProblem(text: string): string | null {
  return day.test(text) && !Number.isNaN(Date.parse(text)) ? null : 'Enter a date.';
}

/** The server's range check (PriceRequestBody), with its message; null until From is a date too. */
export function rangeProblem(from: string, to: string): string | null {
  if (dayProblem(from) !== null) {
    return null;
  }
  const days = (Date.parse(to) - Date.parse(from)) / 86_400_000;
  return days < 0 || days >= longestRange
    ? 'A range starts on or before its last day and spans at most ten years.'
    : null;
}

function message(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const problem = error.error as { detail?: unknown; errors?: { message?: unknown }[] } | null;
    const field = problem?.errors?.find((e) => typeof e.message === 'string')?.message;
    if (typeof field === 'string') {
      return field;
    }
    if (typeof problem?.detail === 'string') {
      return problem.detail;
    }
  }
  return 'The comparison could not be made. Try again.';
}
