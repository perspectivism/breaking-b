import { Component, input, model } from '@angular/core';

/**
 * A section of a long page as one row: its heading and its answer, always in view, and the rest once it is opened
 * (ADM-02, ADM-06). A problem goes in the answer, so a closed row shows it. Opening one never closes another.
 */
@Component({
  selector: 'app-fold',
  styleUrl: './fold.scss',
  host: { '[class.compact]': 'compact()' },
  template: `
    <details [open]="open()" (toggle)="open.set($any($event.target).open)">
      <summary>
        <span
          class="heading"
          role="heading"
          tabindex="-1"
          [attr.aria-level]="level()"
          [id]="name()"
          >{{ heading() }}</span
        >
        <span class="answer"><ng-content select="[answer]" /></span>
      </summary>
      <div class="body"><ng-content /></div>
    </details>
  `,
})
export class Fold {
  /** The heading's ID, which a page moves focus to when a change takes a button away. */
  readonly name = input.required<string>();
  readonly heading = input.required<string>();
  /** The heading's level, below the headings it stands under. */
  readonly level = input(2);
  /** One of a long list: closer together, with room for a long name on one line. */
  readonly compact = input(false);
  readonly open = model(false);
}
