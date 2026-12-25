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
    <!-- The browser tells of a row it opens or closes only later, and by then a changed list may have taken the row away
         with its last word unsaid: a press says so at once. The later word stays for a row that Find in page opens. -->
    <details #row [open]="open()" (toggle)="open.set(row.open)">
      <summary (click)="press($event, row)">
        <span class="heading" role="heading" [attr.aria-level]="level()" [id]="name()">{{
          heading()
        }}</span>
        <span class="answer"><ng-content select="[answer]" /></span>
      </summary>
      <div class="body"><ng-content /></div>
    </details>
  `,
})
export class Fold {
  /** The heading's ID. A page that moves focus to it, when a change takes a button away, reaches the row's summary. */
  readonly name = input.required<string>();
  readonly heading = input.required<string>();
  /** The heading's level, below the headings it stands under. */
  readonly level = input(2);
  /** One of a long list: closer together, with room for a long name on one line. */
  readonly compact = input(false);
  readonly open = model(false);

  protected press(event: Event, row: HTMLDetailsElement): void {
    if (!event.defaultPrevented) {
      event.preventDefault();
      row.open = !row.open;
      this.open.set(row.open);
    }
  }
}
