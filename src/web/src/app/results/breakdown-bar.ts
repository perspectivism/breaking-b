import { Component, input } from '@angular/core';
import { dollars, type Bar } from './view';

/**
 * The Medicare and patient breakdown for one deductible scenario (DSN-08): one horizontal bar drawn only when its
 * segments add up to the allowed amount. The bar is decoration; the same amounts are the text beside it.
 */
@Component({
  selector: 'app-breakdown-bar',
  styleUrl: './breakdown-bar.scss',
  template: `
    <figure>
      @if (bar().name) {
        <figcaption>{{ bar().name }}</figcaption>
      }
      <div class="bar" aria-hidden="true">
        @for (s of bar().segments; track s.kind) {
          @if (s.share > 0) {
            <span [class]="s.kind" [style.flex-grow]="s.share"></span>
          }
        }
      </div>
      <ul>
        <!-- A reduction of nothing says nothing; Medicare paying nothing does. -->
        @for (s of bar().segments; track s.kind) {
          @if (s.kind !== 'reduction' || s.value !== '0.00') {
            <li>
              <span [class]="'key ' + s.kind" aria-hidden="true"></span>
              {{ s.name }} <span class="amount">{{ dollars(s.value) }}</span>
            </li>
          }
        }
      </ul>
    </figure>
  `,
})
export class BreakdownBar {
  readonly bar = input.required<Bar>();
  protected readonly dollars = dollars;
}
