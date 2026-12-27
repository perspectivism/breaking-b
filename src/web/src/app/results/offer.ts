import { Component, inject, input } from '@angular/core';
import type { Schemas } from '../api/api';
import { WorksheetStore } from '../worksheet/worksheet-store';
import { lineNames } from './view';

/**
 * The reference-date offer beside the requested-date amounts (ENG-12): one button for a single date, or each
 * set's date and what it returns with one button that accepts them all.
 */
@Component({
  selector: 'app-offer',
  styleUrl: './offer.scss',
  template: `
    <div class="offer">
      @if (offer().sets.length === 1) {
        @let set = offer().sets[0];
        @if (set.reason.text !== said()) {
          <p>{{ set.reason.text }}</p>
        }
        <button
          type="button"
          [attr.aria-disabled]="store.inFlight()"
          (click)="store.acceptOffer(offer())"
        >
          Estimate with earlier rates ({{ set.date }})
        </button>
        <p class="hint">{{ splitText(set) }}</p>
      } @else if (offer().sets.length > 1) {
        <p>Rates for these lines are not loaded for the date entered. Earlier rates are:</p>
        <ul>
          @for (set of offer().sets; track set.date + set.lines.join()) {
            <li>{{ lineNames(set.lines) }}: as of {{ set.date }}. {{ splitText(set) }}</li>
          }
        </ul>
        <button
          type="button"
          [attr.aria-disabled]="store.inFlight()"
          (click)="store.acceptOffer(offer())"
        >
          Estimate with earlier rates
        </button>
      }
      @for (x of offer().refused; track x.line) {
        <p>Line {{ x.line }}: {{ x.text }}</p>
      }
    </div>
  `,
})
export class Offer {
  readonly offer = input.required<Schemas['OfferBody']>();
  /** What the page says above it already. */
  readonly said = input('');
  protected readonly store = inject(WorksheetStore);
  protected readonly lineNames = lineNames;

  protected splitText(set: Schemas['OfferedSetBody']): string {
    return set.split
      ? 'Includes the Medicare and patient split.'
      : 'The fee schedule amount only: the Medicare and patient split is unavailable for that date.';
  }
}
