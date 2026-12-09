import { Component, computed, input } from '@angular/core';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import type { Priced } from './worksheet-store';

/** Dollars from a decimal string, without rounding: "1234.5" becomes "$1,234.50". */
export function dollars(value: string): string {
  const [whole, cents = ''] = value.split('.');
  return `$${whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',')}.${cents.padEnd(2, '0')}`;
}

/** The estimate's amounts, labeled Last priced estimate while edits are pending (WS-07, RES-04). */
@Component({
  selector: 'app-estimate-summary',
  imports: [Status],
  styleUrl: './estimate-summary.scss',
  template: `
    <section aria-labelledby="estimate-heading">
      <h2 id="estimate-heading">Estimate</h2>
      @if (priced(); as p) {
        @if (!current()) {
          <p class="last">
            <app-status kind="info">Last priced estimate</app-status>
            For the inputs before your changes. Reprice to update it.
          </p>
        }
        @if (p.outcome.kind === 'unpriced') {
          <p><app-status kind="muted">Estimate unavailable</app-status></p>
          <p>{{ p.outcome.result.detail }}</p>
          @if (p.outcome.result.availablePricingDates.length > 0) {
            <p class="hint">
              Available pricing dates: {{ ranges(p.outcome.result.availablePricingDates) }}
            </p>
          }
        } @else {
          @let result = p.outcome.result;
          <table>
            <caption class="visually-hidden">
              Allowed amount by line
            </caption>
            <thead>
              <tr>
                <th scope="col">Line</th>
                <th scope="col">Code</th>
                <th scope="col">Payment system</th>
                <th scope="col" class="amount">Allowed amount</th>
              </tr>
            </thead>
            <tbody>
              @for (line of result.lines; track line.id) {
                @if (line.estimates.length === 0) {
                  <tr>
                    <th scope="row">Line {{ line.id }}</th>
                    <td>{{ line.input.code }}</td>
                    <td colspan="2">
                      <app-status kind="muted">Estimate unavailable</app-status>
                      {{ line.unavailable?.text }}
                    </td>
                  </tr>
                }
                @for (estimate of line.estimates; track $index) {
                  @let allowed = estimate.amounts['allowed'];
                  <tr>
                    <th scope="row">Line {{ line.id }}</th>
                    <td>{{ line.input.code }}</td>
                    <td>{{ estimate.paymentSystem }}</td>
                    <td class="amount">
                      @if (allowed?.value; as value) {
                        {{ dollars(value) }}
                      } @else {
                        <app-status kind="muted">Unavailable</app-status>
                        {{ allowed?.reason?.text }}
                      }
                    </td>
                  </tr>
                }
              }
            </tbody>
            @if (allowedTotals().length > 0) {
              <tfoot>
                @for (total of allowedTotals(); track $index) {
                  <tr>
                    <th scope="row" colspan="3">Total, {{ total.paymentSystem }}</th>
                    <td class="amount">
                      @if (total.value.value; as value) {
                        {{ dollars(value) }}
                      } @else {
                        <app-status kind="muted">Unavailable</app-status>
                      }
                    </td>
                  </tr>
                }
              </tfoot>
            }
          </table>
          <p class="note">{{ result.note }}</p>
        }
      } @else {
        <p class="empty">Add a line and choose Price to see the estimate.</p>
      }
    </section>
  `,
})
export class EstimateSummary {
  readonly priced = input.required<Priced | null>();
  readonly current = input.required<boolean>();
  protected readonly dollars = dollars;

  protected readonly allowedTotals = computed(() => {
    const outcome = this.priced()?.outcome;
    return outcome?.kind === 'priced'
      ? outcome.result.totals.filter((t) => t.amount === 'allowed')
      : [];
  });

  protected ranges(ranges: readonly Schemas['DateRangeBody'][]): string {
    return ranges.map((r) => (r.from === r.to ? r.from : `${r.from} to ${r.to}`)).join(', ');
  }
}
