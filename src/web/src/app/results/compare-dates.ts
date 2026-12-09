import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, input, signal } from '@angular/core';
import type { Subscription } from 'rxjs';
import { Api, type Schemas } from '../api/api';
import { Status } from '../shared/status';
import { request, type Worksheet } from '../worksheet/model';
import { type Span, StepChart } from './step-chart';
import { dollars, systemName } from './view';

type Comparison = Schemas['ComparisonBody'];

type State =
  | { readonly kind: 'idle' }
  | { readonly kind: 'running' }
  | { readonly kind: 'done'; readonly comparison: Comparison }
  | { readonly kind: 'failed'; readonly message: string };

/**
 * Historical comparison (EXP-07): the last priced inputs on two dates, with the difference, the percentage change
 * and what changed; or over a date range, as a step chart per payment system (DSN-08) and a table.
 */
@Component({
  selector: 'app-compare-dates',
  imports: [Status, StepChart],
  styleUrl: './compare-dates.scss',
  template: `
    <form (submit)="$event.preventDefault(); compare()">
      <fieldset>
        <legend>Compare</legend>
        <label>
          <input
            type="radio"
            name="compare-kind"
            [checked]="kind() === 'dates'"
            (change)="kind.set('dates')"
          />
          Two dates
        </label>
        <label>
          <input
            type="radio"
            name="compare-kind"
            [checked]="kind() === 'range'"
            (change)="kind.set('range')"
          />
          Date range
        </label>
      </fieldset>
      <div class="dates">
        <label>
          {{ kind() === 'dates' ? 'First date' : 'From' }}
          <input type="date" [value]="from()" (input)="from.set($any($event.target).value)" />
        </label>
        <label>
          {{ kind() === 'dates' ? 'Second date' : 'To' }}
          <input type="date" [value]="to()" (input)="to.set($any($event.target).value)" />
        </label>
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
                  <th scope="row">{{ row.name }}</th>
                  @for (cell of row.cells; track $index) {
                    <td class="amount">{{ cell }}</td>
                  }
                  <td class="amount">{{ row.difference }}</td>
                  <td class="amount">{{ row.percent }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        @if (c.changes.length > 0) {
          <ul class="changes" aria-label="What changed">
            @for (change of c.changes; track $index) {
              <li>Line {{ change.line }}, what changed: {{ change.text }}</li>
            }
          </ul>
        }
      } @else {
        @for (chart of charts(); track chart.label) {
          <app-step-chart [spans]="chart.spans" [label]="chart.label" />
        }
        <div class="scroll" tabindex="0" role="region" aria-label="Allowed amount over the range">
          <table>
            <caption class="visually-hidden">
              Allowed amount over the range
            </caption>
            <thead>
              <tr>
                <th scope="col">From</th>
                <th scope="col">To</th>
                @for (row of rows(); track row.key) {
                  <th scope="col" class="amount">{{ row.name }}</th>
                }
                <th scope="col">Releases</th>
              </tr>
            </thead>
            <tbody>
              @for (p of c.points; track p.from; let i = $index) {
                <tr>
                  <td class="date">{{ p.from }}</td>
                  <td class="date">{{ p.to }}</td>
                  @for (row of rows(); track row.key) {
                    <td class="amount">{{ row.cells[i] }}</td>
                  }
                  <td>{{ releases(p) }}</td>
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
    const keys = new Map<string, { line: string; system: string | null }>();
    for (const p of c.points) {
      for (const l of p.lines) {
        keys.set(`${l.line}|${l.paymentSystem ?? ''}`, { line: l.line, system: l.paymentSystem });
      }
    }
    const several = new Set([...keys.values()].map((k) => k.line)).size < keys.size;
    return [...keys].map(([key, k]) => {
      const difference = c.differences.find(
        (d) => d.line === k.line && d.paymentSystem === k.system,
      );
      return {
        key,
        name: `Line ${k.line}${several && k.system ? `, ${systemName(k.system)}` : ''}`,
        cells: c.points.map((p) => {
          const l = p.lines.find((x) => `${x.line}|${x.paymentSystem ?? ''}` === key);
          return l?.allowed
            ? dollars(l.allowed)
            : `No estimate${l?.reason ? `: ${l.reason.text}` : ''}`;
        }),
        difference: difference ? dollars(difference.difference) : '',
        percent: difference?.percent ? `${difference.percent} percent` : '',
      };
    });
  });

  /** One chart per payment system, from its totals; never two systems in one chart (DSN-08). */
  protected readonly charts = computed(() => {
    const c = this.comparison();
    if (!c) {
      return [];
    }
    const systems = [...new Set(c.points.flatMap((p) => p.totals.map((t) => t.paymentSystem)))];
    return systems.map((system) => ({
      label: `Allowed amount, ${systemName(system)}`,
      spans: c.points.map((p): Span => {
        const t = p.totals.find((x) => x.paymentSystem === system);
        return { from: p.from, to: p.to, amount: t?.status === 'complete' ? t.allowed : null };
      }),
    }));
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => this.subscription?.unsubscribe());
  }

  protected releases(point: Schemas['ComparisonPoint']): string {
    return [...new Set(point.lines.flatMap((l) => l.releases))].join(', ');
  }

  protected compare(): void {
    if (this.state().kind === 'running') {
      return;
    }
    const from = this.from();
    const to = this.to();
    if (!/^\d{4}-\d{2}-\d{2}$/.test(from) || !/^\d{4}-\d{2}-\d{2}$/.test(to)) {
      this.state.set({ kind: 'failed', message: 'Enter both dates.' });
      return;
    }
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
            ? { kind: 'done', comparison: result.comparison }
            : { kind: 'failed', message: 'The comparison could not be made.' },
        );
      },
      error: (error: unknown) => {
        this.state.set({ kind: 'failed', message: message(error) });
      },
    });
  }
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
