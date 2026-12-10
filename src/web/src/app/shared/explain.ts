import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, input, signal } from '@angular/core';
import { Api, type Schemas } from '../api/api';
import { sourceText } from './source-text';
import { Status } from './status';

/**
 * **Explain in plain language** beside a code's description (AI-14): Foundry's explanation, labeled **AI
 * explanation**, shown beside the CMS description it explains, whose source stays visible (EXP-09). It never
 * replaces the description.
 */
@Component({
  selector: 'app-explain',
  imports: [Status],
  styleUrl: './explain.scss',
  template: `
    @if (explanation(); as x) {
      <div class="explanation" role="region" [attr.aria-label]="'AI explanation of ' + x.code">
        <p>
          <app-status kind="info">{{ x.label }}</app-status> {{ x.text }}
        </p>
        <p class="hint">
          Explains the CMS {{ x.originalType }} description: “{{ x.original }}” ·
          {{ sourceText(x.source) }}
        </p>
      </div>
    } @else {
      <button type="button" class="link" [disabled]="busy()" (click)="explain()">
        {{ busy() ? 'Explaining…' : 'Explain in plain language' }}
      </button>
    }
    @if (problem()) {
      <p role="status">
        <app-status kind="muted">{{ problem() }}</app-status>
      </p>
    }
  `,
})
export class Explain {
  readonly code = input.required<string>();
  /** The date of service whose description to explain. */
  readonly date = input<string | null>(null);

  private readonly api = inject(Api);
  protected readonly explanation = signal<Schemas['ExplainCodeResponse'] | null>(null);
  protected readonly busy = signal(false);
  protected readonly problem = signal('');
  protected readonly sourceText = sourceText;

  protected explain(): void {
    this.busy.set(true);
    this.problem.set('');
    this.api.explain({ code: this.code(), date: this.date() }).subscribe({
      next: (x) => {
        this.explanation.set(x);
        this.busy.set(false);
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.problem.set(aiProblem(error));
      },
    });
  }
}

/** What to tell the user when AI could not answer: the server's reason when it gave one (ai.md). */
export function aiProblem(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const body = error.error as { detail?: unknown } | null;
    if (typeof body?.detail === 'string') {
      return body.detail;
    }
    if (error.status === 0) {
      return 'Breaking B could not be reached. Check your connection, then try again.';
    }
  }
  return 'AI could not answer. Try again later.';
}
