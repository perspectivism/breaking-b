import { Component, input } from '@angular/core';
import { Sparkles } from './sparkles';

/**
 * What stands where an AI answer will be while it is worked out: what was asked, what is happening, and light moving
 * around the edge and over the lines to come. It stands still for people who turn motion off (DSN-07).
 */
@Component({
  selector: 'app-working-card',
  imports: [Sparkles],
  styleUrl: './working-card.scss',
  template: `
    <div class="answer working">
      <div class="card">
        @if (asked()) {
          <p class="asked">{{ asked() }}</p>
        }
        <p class="doing">
          <app-sparkles />
          {{ doing() }}
        </p>
        <div class="lines" aria-hidden="true">
          <span></span>
          <span></span>
          <span></span>
        </div>
      </div>
    </div>
  `,
})
export class WorkingCard {
  /** What was asked, where the page does not show it already. */
  readonly asked = input('');
  readonly doing = input.required<string>();
}
