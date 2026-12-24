import { Component, input, output } from '@angular/core';
import { focusLater } from './focus-later';
import { Status } from './status';

/**
 * Says that something could not be read, with Try again. The button goes as the reading starts again, so the heading named
 * takes the keyboard: a keyboard or a screen reader otherwise starts from the top of the page.
 */
@Component({
  selector: 'app-read-failed',
  imports: [Status],
  template: `
    <p role="alert">
      <app-status kind="critical">{{ text() }}</app-status>
      <button type="button" (click)="press()">Try again</button>
    </p>
  `,
})
export class ReadFailed {
  readonly text = input.required<string>();
  /** The ID of the heading, which takes focus (tabindex -1). */
  readonly heading = input.required<string>();
  readonly again = output();

  protected press(): void {
    this.again.emit();
    focusLater(this.heading());
  }
}
