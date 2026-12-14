import { Component, computed, inject, input, linkedSignal, output, signal } from '@angular/core';
import { Api, aiProblem, type Schemas } from '../api/api';
import { Status } from '../shared/status';
import { amountKinds, amountName, dollars, fillsText } from './view';

/** The general questions anyone can ask, also about results from an upload (AI-01, BULK-08). */
export const predefinedQuestions: readonly { readonly id: string; readonly text: string }[] = [
  { id: 'what-is-allowed-amount', text: 'What is the Medicare allowed amount?' },
  { id: 'how-fee-schedules-work', text: 'How do Medicare fee schedules work?' },
  { id: 'how-cost-sharing-works', text: 'How do the Part B deductible and coinsurance work?' },
  { id: 'what-modifiers-do', text: 'What do HCPCS modifiers do in pricing?' },
  { id: 'why-estimates-differ', text: 'Why can an estimate differ from what Medicare pays?' },
];

/** Suggested questions about the estimate shown, which fill the question box (RES-03). */
export const suggestedQuestions: readonly string[] = [
  'Why this payment system?',
  'What changed since last year?',
];

/** Suggested first for a line that could not be priced, or one with an amount missing (AI-01, ADR 0045). */
export const unpricedQuestions: readonly string[] = [
  "Why couldn't this be priced?",
  'What would it take to price it?',
];
export const partialQuestions: readonly string[] = ['Why is an amount missing?'];

/**
 * **Ask about this price** (AI-01, RES-03): a question about one line of the result shown, answered from its calculation
 * trace, its reasons, labels and checks, and CMS documents, each fact with its citations and interpretation labeled.
 * It is offered for a line that could not be priced too, to say why (ADR 0045). A result priced from an upload
 * gets the general questions only (BULK-08, WS-05). A changed price the answer needed comes from the engine, with
 * its own amounts.
 */
@Component({
  selector: 'app-ask-box',
  imports: [Status],
  styleUrl: './ask-box.scss',
  template: `
    <section class="ask" aria-labelledby="ask-heading">
      <h3 id="ask-heading">Ask about this price</h3>
      <p class="hint">
        Ask questions to learn more about this result, such as why a line could or couldn't be
        priced and what you can do next. Answers cite Breaking B's calculation, its reasons and CMS
        documents. AI never sets a price.
      </p>
      @if (!uploadMarked()) {
        <ul class="suggested" aria-label="Suggested questions">
          @for (q of suggested(); track q) {
            <li>
              <button type="button" class="chip" (click)="question.set(q)">{{ q }}</button>
            </li>
          }
        </ul>
        @if (lineIds().length > 1) {
          <div class="field">
            <label for="ask-line">Line</label>
            <select id="ask-line" (change)="line.set($any($event.target).value)">
              @for (id of lineIds(); track id) {
                <option [value]="id" [selected]="id === chosenLine()">Line {{ id }}</option>
              }
            </select>
          </div>
        }
        <div class="field">
          <label for="ask-question">Ask a question</label>
          <textarea
            id="ask-question"
            rows="2"
            maxlength="500"
            [value]="question()"
            (input)="question.set($any($event.target).value)"
          ></textarea>
        </div>
        <button
          type="button"
          class="primary"
          [disabled]="busy() || question().trim().length === 0"
          (click)="ask()"
        >
          Ask
        </button>
      } @else {
        <p class="hint">
          Some inputs came from an upload, so only general questions can be asked: nothing from this
          estimate is sent to AI.
        </p>
      }
      <h4 id="general-heading" class="general">General questions</h4>
      <ul class="predefined" aria-labelledby="general-heading">
        @for (q of predefined; track q.id) {
          <li>
            <button type="button" class="link" [disabled]="busy()" (click)="askGeneral(q.id)">
              {{ q.text }}
            </button>
          </li>
        }
      </ul>
      <div role="status">
        @if (busy()) {
          <p class="hint">Asking…</p>
        }
        @if (problem()) {
          <p>
            <app-status kind="muted">{{ problem() }}</app-status>
          </p>
        }
      </div>
      @if (answer(); as a) {
        <div class="answer">
          <p>
            <app-status kind="info">{{ a.label }}</app-status>
          </p>
          @for (s of a.answer; track $index) {
            <p [class]="s.kind">
              @if (s.kind === 'interpretation') {
                <strong>Interpretation:</strong>
              }
              {{ s.text }}
              @for (c of s.citations; track c) {
                <a class="cite" [href]="'#cite-' + c">[{{ number(c) }}]</a>
              }
            </p>
          }
          @if (a.priceAgain; as w) {
            <div class="again">
              <h4>Priced again for this answer: line {{ w.line }}, {{ changed(w.changes) }}</h4>
              <p class="hint">Calculated by Breaking B, not by AI.</p>
              @if (w.result; as r) {
                @for (l of r.lines; track l.id) {
                  @for (e of l.estimates; track e.paymentSystem) {
                    <dl>
                      @for (kind of shownKinds(e); track kind[0]) {
                        <dt>{{ kind[0] }}</dt>
                        <dd>{{ kind[1] }}</dd>
                      }
                    </dl>
                  }
                }
              } @else {
                <p>{{ w.problem }}</p>
              }
            </div>
          }
          @if (a.citations.length > 0) {
            <ol class="citations" aria-label="Sources">
              @for (c of a.citations; track c.id) {
                <li [id]="'cite-' + c.id">
                  @if ((c.kind === 'document' || c.kind === 'finding') && c.url) {
                    <a [href]="c.url" target="_blank" rel="noopener noreferrer">{{ c.title }}</a>
                  } @else {
                    {{ c.title }}
                  }
                  @if (c.section) {
                    , {{ c.section }}
                  }
                  @if (c.firstPage) {
                    , page {{ c.firstPage
                    }}{{ c.lastPage && c.lastPage !== c.firstPage ? '–' + c.lastPage : '' }}
                  }
                </li>
              }
            </ol>
          }
        </div>
      }
      @if ((answer() || problem()) && lineLookup(); as l) {
        <p class="hint">
          Breaking B is missing the {{ fills(l.fields ?? []) }} for line {{ l.line }}, so an answer
          may need a web lookup.
          <button type="button" class="link" (click)="lookup.emit([l])">
            Look up the {{ fills(l.fields ?? []) }} on the web · Paid lookup
          </button>
        </p>
      }
    </section>
  `,
})
export class AskBox {
  /** The request that was priced. */
  readonly request = input.required<Schemas['PriceRequestBody']>();
  readonly bundleId = input<string | null>(null);
  readonly lineIds = input.required<readonly string[]>();
  /** Whether any input came from an upload: then only general questions (WS-05). */
  readonly uploadMarked = input(false);
  /** The lines with no estimate, and those with an amount missing, which get questions about why. */
  readonly unpricedLines = input<readonly string[]>([]);
  readonly partialLines = input<readonly string[]>([]);
  /** The lines a web lookup can fill, with their fields, when web lookup is on (AI-04). */
  readonly lookups = input<readonly Schemas['LookupItemBody'][]>([]);
  /** The same approval as everywhere: the lookup preview for the asked line (AI-01, AI-04). */
  readonly lookup = output<readonly Schemas['LookupItemBody'][]>();

  private readonly api = inject(Api);
  protected readonly predefined = predefinedQuestions;
  protected readonly suggested = computed(() => {
    const line = this.chosenLine();
    return line !== null && this.unpricedLines().includes(line)
      ? unpricedQuestions
      : line !== null && this.partialLines().includes(line)
        ? [...partialQuestions, ...suggestedQuestions]
        : suggestedQuestions;
  });
  protected readonly line = signal<string | null>(null);
  protected readonly chosenLine = computed(() => this.line() ?? this.lineIds().at(0) ?? null);
  /** What a web lookup could fill on the asked line; never for upload-marked estimates (BULK-08). */
  protected readonly lineLookup = computed(() =>
    this.uploadMarked() ? null : (this.lookups().find((l) => l.line === this.chosenLine()) ?? null),
  );
  protected readonly fills = fillsText;
  protected readonly question = signal('');
  protected readonly busy = signal(false);
  /** Cleared when another estimate is shown: an answer belongs to the estimate it was asked about. */
  protected readonly problem = linkedSignal<Schemas['PriceRequestBody'], string>({
    source: this.request,
    computation: () => '',
  });
  protected readonly answer = linkedSignal<
    Schemas['PriceRequestBody'],
    Schemas['AnswerResponse'] | null
  >({ source: this.request, computation: () => null });

  protected ask(): void {
    this.send({
      question: this.question().trim(),
      request: this.request(),
      bundleId: this.bundleId(),
      line: this.chosenLine(),
    });
  }

  protected askGeneral(id: string): void {
    this.send({ questionId: id });
  }

  /** Citation numbers in the order the answer lists them. */
  protected number(id: string): number {
    return (this.answer()?.citations.findIndex((c) => c.id === id) ?? -1) + 1;
  }

  /** The available amounts of an estimate priced again, by name, in the usual order. */
  protected shownKinds(e: Schemas['EstimateBody']): [string, string][] {
    const shown: [string, string][] = [];
    for (const kind of amountKinds) {
      const amount = e.amounts[kind] as Schemas['AmountBody'] | undefined;
      if (amount?.status === 'available' && amount.value) {
        shown.push([amountName(kind), dollars(amount.value)]);
      }
    }
    return shown;
  }

  /** What the answer changed to price again, in words. */
  protected changed(c: Schemas['WhatIfChanges']): string {
    return [
      c.modifiers && `modifiers ${c.modifiers.join(' ') || 'none'}`,
      c.units && `units ${c.units}`,
      c.setting && `setting ${c.setting}`,
      c.rentalMonth != null && `rental month ${String(c.rentalMonth)}`,
    ]
      .filter(Boolean)
      .join(', ');
  }

  private send(body: Schemas['QuestionBody']): void {
    this.busy.set(true);
    this.problem.set('');
    this.answer.set(null);
    this.api.ask(body).subscribe({
      next: (a) => {
        this.busy.set(false);
        this.answer.set(a);
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.problem.set(aiProblem(error));
      },
    });
  }
}
