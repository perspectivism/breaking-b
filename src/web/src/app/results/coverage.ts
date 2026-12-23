import { Component, input } from '@angular/core';
import type { Schemas } from '../api/api';
import { sourceText } from '../shared/source-text';
import { Status } from '../shared/status';

/**
 * A code's CMS coverage indicator with its source (CODE-06), marked with the critical status when it says Medicare
 * does not cover the code (DSN-06). Shown with a line's amounts, or where its amounts would be when it has none.
 */
@Component({
  selector: 'app-coverage',
  imports: [Status],
  styleUrl: './coverage.scss',
  template: `
    @let c = coverage();
    <p class="coverage">
      @if (c.notCovered) {
        <app-status kind="critical">Not covered</app-status>
      }
      {{ c.text }}
      @if (c.source && sourced()) {
        <span class="badge">{{ sourceText(c.source) }}</span>
      }
    </p>
  `,
})
export class Coverage {
  readonly coverage = input.required<Schemas['CoverageBody']>();
  /** Whether its source is said here; a priced line says it with the code's. */
  readonly sourced = input(true);
  protected readonly sourceText = sourceText;
}
