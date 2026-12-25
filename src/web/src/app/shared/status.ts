import { Component, input } from '@angular/core';

/** The six statuses (DSN-06); each means one thing everywhere. */
export type StatusKind = 'neutral' | 'good' | 'info' | 'caution' | 'critical' | 'muted';

/** A status: its icon and its word together, never color alone (WCAG 1.4.1). */
@Component({
  selector: 'app-status',
  styleUrl: './status.scss',
  host: { '[class]': 'kind()' },
  template: `
    <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false">
      @switch (kind()) {
        @case ('neutral') {
          <path d="M3 8.5l3 3 7-7" />
        }
        @case ('good') {
          <path d="M3 8.5l3 3 7-7" />
        }
        @case ('info') {
          <circle cx="8" cy="8" r="6.5" />
          <path d="M8 7v4.5M8 4.5v.5" />
        }
        @case ('caution') {
          <path d="M8 1.75l6.75 12.5H1.25z" />
          <path d="M8 6v4M8 11.75v.5" />
        }
        @case ('critical') {
          <path d="M5.3 1.5h5.4l3.8 3.8v5.4l-3.8 3.8H5.3l-3.8-3.8V5.3z" />
          <path d="M8 4.5v4.5M8 11v.5" />
        }
        @case ('muted') {
          <path d="M3.5 8h9" />
        }
      }
    </svg>
    <span><ng-content /></span>
  `,
})
export class Status {
  readonly kind = input.required<StatusKind>();
}
