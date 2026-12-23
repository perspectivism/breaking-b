import { Component, computed, inject, input, output } from '@angular/core';
import {
  amountText,
  groups,
  settingName,
  shownValue,
  partial,
  qpStatusName,
  systemName,
} from '../results/view';
import { LineRates } from './line-rates';
import { WorksheetStore } from './worksheet-store';

/**
 * The claim at a glance and its one main button (WS-07, WS-09): what Medicare allows once priced, by payment system, or
 * how far the lines are before that; what is happening; and what to do when there is nothing to price. Beside the lines
 * on a wide screen, and along the bottom of the window on a narrow one.
 */
@Component({
  selector: 'app-price-panel',
  styleUrl: './price-panel.scss',
  template: `
    <aside class="panel" aria-label="Claim summary">
      <div class="figures" [class.dim]="store.markers().pending">
        @for (total of totals(); track total.key) {
          <p class="fade">
            <span class="caption">Medicare allows{{ total.name ? ', ' + total.name : '' }}</span>
            <span class="total" [class.small]="totals().length > 1">{{ total.amount }}</span>
            @if (total.partial) {
              <span class="caption">for the lines with a price</span>
            }
          </p>
        } @empty {
          <p class="heading">{{ heading() }}</p>
          <p class="caption progress">{{ progress() }}</p>
        }
      </div>
      <div class="go">
        <button
          id="price"
          type="button"
          aria-keyshortcuts="Control+Enter Meta+Enter"
          [attr.aria-disabled]="store.inFlight()"
          (click)="price.emit()"
        >
          {{ store.action() }}
        </button>
        <!-- One cell under the button for Changes pending, or the progress and Cancel while pricing: nothing moves, and a
             second press never lands on Cancel. -->
        <div class="state">
          <p role="status">
            @if (store.markers().pending && !store.inFlight()) {
              Changes pending
            }
          </p>
          <span class="busy" [class.idle]="!store.inFlight()">
            <span role="status">
              @if (store.inFlight()) {
                <span class="delayed">Pricing…</span>
              }
            </span>
            <button type="button" class="link" (click)="canceled.emit()">Cancel</button>
          </span>
        </div>
      </div>
      <div role="alert">
        @if (notice() || store.failure()) {
          <p class="notice enter">{{ notice() || store.failure() }}</p>
        }
      </div>
    </aside>
  `,
})
export class PricePanel {
  protected readonly store = inject(WorksheetStore);
  private readonly rates = inject(LineRates);
  /** Why Price did nothing, and what to do. */
  readonly notice = input('');
  readonly price = output();
  readonly canceled = output();

  /** The allowed amount of each payment system, setting and status: never one sum across them (ENG-09). */
  protected readonly totals = computed(() => {
    const outcome = this.store.priced()?.outcome;
    if (outcome?.kind !== 'priced') {
      return [];
    }
    const all = groups(outcome.result.lines, outcome.result.totals).flatMap((g) => {
      const total = g.totals.get('allowed');
      const shown = total && shownValue(total);
      return total && shown?.status === 'available'
        ? [
            {
              key: g.key,
              name: [
                systemName(g.system),
                g.setting ? settingName(g.setting) : '',
                g.qpStatus ? qpStatusName(g.qpStatus) : '',
              ]
                .filter((t) => t !== '')
                .join(', '),
              amount: amountText(shown),
              partial: partial(total),
            },
          ]
        : [];
    });
    return all.length === 1 ? [{ ...all[0], name: '' }] : all;
  });

  protected readonly heading = computed(() => {
    const lines = this.store.worksheet().lines.length;
    if (this.store.priced() && lines > 0) {
      return 'No estimate yet';
    }
    return lines === 0 ? 'Nothing to price yet' : lines === 1 ? '1 line' : `${String(lines)} lines`;
  });

  protected readonly progress = computed(() => {
    const lines = this.store.worksheet().lines.length;
    if (lines === 0) {
      return 'Add a code to see its Medicare rate.';
    }
    if (this.store.priced()) {
      return 'See below for why, and what to do.';
    }
    const rated = [...this.rates.rates().values()].filter((r) => r.kind === 'rates').length;
    return rated === lines
      ? 'Ready. See what Medicare pays and what the patient pays.'
      : `${String(rated)} of ${String(lines)} with a Medicare rate so far.`;
  });
}
