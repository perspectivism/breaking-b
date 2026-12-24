import { Component, input } from '@angular/core';
import { Status } from '../shared/status';

/**
 * Says that a page's last reading failed while what was read before stays: along the bottom of the window, wherever the
 * page is scrolled, and at its end, so nothing on the page moves. The page keeps trying (ADM-06).
 */
@Component({
  selector: 'app-late',
  imports: [Status],
  host: { class: 'late', role: 'status' },
  template: `
    @if (late()) {
      <p>
        <app-status kind="caution"
          >This page could not be refreshed just now, so it may be out of date. It tries again every
          few seconds.</app-status
        >
      </p>
    }
  `,
})
export class Late {
  readonly late = input.required<boolean>();
}
