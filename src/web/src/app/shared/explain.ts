import { Component, inject, input, signal } from '@angular/core';
import { Api, aiProblem, type Schemas } from '../api/api';
import { sourceText } from './source-text';
import { Status } from './status';

/**
 * **Explain in plain language** beside a code's description (AI-14): Foundry's explanation, labeled **AI
 * explanation**, shown beside the description it explains, whose source stays visible (EXP-09). It never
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
          Explains the {{ x.originalPublisher }} {{ x.originalType }} description: “{{
            x.original
          }}” ·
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
