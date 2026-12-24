import { Component, input, model } from '@angular/core';

/**
 * A section of a long page as one row: its heading and its answer, always in view, and the rest once it is opened
 * (ADM-02, ADM-06). A problem goes in the answer, so a closed row shows it. Opening one never closes another.
 */
@Component({
  selector: 'app-fold',
  styleUrl: './fold.scss',
  template: `
    <details [open]="open()" (toggle)="open.set($any($event.target).open)">
      <summary>
        <h2 [id]="name()" tabindex="-1">{{ heading() }}</h2>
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
  readonly open = model(false);
}
