import { Component, input } from '@angular/core';

/**
 * What stands where an AI answer will be while it is worked out: what was asked, what is happening, and light moving
 * around the edge and over the lines to come. It stands still for people who turn motion off (DSN-07).
 */
@Component({
  selector: 'app-working-card',
  styleUrl: './working-card.scss',
  template: `
    <div class="answer working">
      <div class="card">
        @if (asked()) {
          <p class="asked">{{ asked() }}</p>
        }
        <p class="doing">
          <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
            <path d="M10 3l1.8 5.2L17 10l-5.2 1.8L10 17l-1.8-5.2L3 10l5.2-1.8z" />
            <path d="M18.5 14l.9 2.6 2.6.9-2.6.9-.9 2.6-.9-2.6-2.6-.9 2.6-.9z" />
          </svg>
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
