import { Component, computed, inject, input, output, signal } from '@angular/core';
import { Api, aiProblem, type Schemas } from '../api/api';
import { Status } from './status';

const publishers: Readonly<Record<string, string>> = {
  ADA: "the ADA's",
  AMA: "the AMA's",
  CMS: "CMS's",
};

/**
 * **Explain in plain language** beside a code's description (AI-14): Foundry's explanation, labeled **AI
 * explanation**, shown beside the description it explains and who published it (EXP-09); the file and row go to
 * **About this code** through `explained`. It never replaces the description.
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
          Written by AI from
          {{ publishers[x.originalPublisher] ?? x.originalPublisher }} description, “{{
            x.original
          }}”, and
          @if (x.pages?.length) {
            what {{ x.pages.length === 1 ? 'this page says' : 'these pages say' }}:
            @for (page of x.pages; track page.url) {
              <a [href]="page.url" target="_blank" rel="noopener noreferrer">{{ page.title }}</a>{{
                $last ? '.' : ', '
              }}
            }
          } @else {
            general medical knowledge.
          }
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
  /** An explanation arrived: where the description it explains came from. */
  readonly explained = output<Schemas['SourceBody']>();

  private readonly api = inject(Api);
  private readonly answer = signal<{
    readonly of: string;
    readonly x: Schemas['ExplainCodeResponse'];
  } | null>(null);
  private readonly asked = computed(() => `${this.code()} ${this.date() ?? ''}`);
  /** Only for the code and date asked about: a line whose code changes offers the button again. */
  protected readonly explanation = computed(() => {
    const answer = this.answer();
    return answer?.of === this.asked() ? answer.x : null;
  });
  protected readonly busy = signal(false);
  protected readonly problem = signal('');
  protected readonly publishers = publishers;

  protected explain(): void {
    const of = this.asked();
    this.busy.set(true);
    this.problem.set('');
    this.api.explain({ code: this.code(), date: this.date() }).subscribe({
      next: (x) => {
        this.answer.set({ of, x });
        this.explained.emit(x.source);
        this.busy.set(false);
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.problem.set(aiProblem(error));
      },
    });
  }
}
