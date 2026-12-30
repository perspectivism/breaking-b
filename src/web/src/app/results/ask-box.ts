import {
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  linkedSignal,
  output,
  signal,
} from '@angular/core';
import type { Subscription } from 'rxjs';
import { Api, aiProblem, type Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { Status } from '../shared/status';
import { WorksheetStore } from '../worksheet/worksheet-store';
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

/** How long an answer takes before the wait is explained again. */
const patience = 8_000;

/** How long a written answer may take, in milliseconds, before its card says that it is coming. */
const noticeable = 500;

/**
 * **Ask about this price** (AI-01, RES-03): a question about one line of the result shown, answered from its calculation
 * trace, its reasons, labels and checks, and CMS documents, each fact with its citations and interpretation labeled.
 * It is offered for a line that could not be priced too, to say why (ADR 0045). A result priced from an upload
 * gets the general questions only (BULK-08, WS-05). A changed price the answer needed comes from the engine, with
 * its own amounts, and a code it needed from Breaking B's own search, to add to the claim. The general questions have
 * written answers, without AI. While it works, the answer's card is open, with light moving along its edge.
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
      @if (!uploadMarked() && account.webLookupOn()) {
        <p class="hint">
          If nothing here answers your question, CMS and Medicare contractor websites are searched
          (paid lookup). Only your question is sent, so leave out patient details.
        </p>
      }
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
          [disabled]="busy() !== null || question().trim().length === 0"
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
            <button type="button" class="link" [disabled]="busy() !== null" (click)="askGeneral(q)">
              {{ q.text }}
            </button>
          </li>
        }
      </ul>
      <div role="status">
        @if (busy(); as b) {
          <div class="answer working">
            <div class="card">
              <p class="asked">{{ b.question }}</p>
              <p class="doing">
                <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
                  <path d="M10 3l1.8 5.2L17 10l-5.2 1.8L10 17l-1.8-5.2L3 10l5.2-1.8z" />
                  <path d="M18.5 14l.9 2.6 2.6.9-2.6.9-.9 2.6-.9-2.6-2.6-.9 2.6-.9z" />
                </svg>
                {{ b.doing }}
              </p>
              <div class="lines" aria-hidden="true">
                <span></span>
                <span></span>
                <span></span>
              </div>
            </div>
          </div>
        }
        @if (problem()) {
          <p>
            <app-status kind="muted">{{ problem() }}</app-status>
          </p>
        }
        @if (answer()) {
          <span class="visually-hidden">The answer to “{{ asked() }}” is below.</span>
        }
      </div>
      @if (answer(); as a) {
        <div class="answer fade">
          <div class="card">
            <p class="asked">{{ asked() }}</p>
            <p>
              <app-status kind="info">{{ a.label }}</app-status>
            </p>
            @if (a.webSearched && !a.noSource) {
              <p class="hint">
                Nothing here answered this, so CMS and Medicare contractor websites were searched.
              </p>
            }
            @for (s of a.answer; track $index) {
              <p [class]="s.kind">
                @if (s.kind === 'interpretation') {
                  <strong>Interpretation:</strong>
                }
                {{ start(s.text) }}
                <span class="end"
                  >{{ lastWord(s.text) }}
                  @for (c of cited(s.citations); track c) {
                    <a [href]="'#cite-' + c">[{{ number(c) }}]</a>
                  }
                </span>
              </p>
            }
            @if (a.codes?.length) {
              <ul class="codes" aria-label="Codes found">
                @for (item of a.codes; track item.code) {
                  <li>
                    <span>
                      <strong>{{ item.code }}</strong> {{ item.description }}
                    </span>
                    @if (added().get(item.code); as line) {
                      <app-status kind="good">Added as line {{ line }}</app-status>
                    } @else {
                      <button
                        type="button"
                        [attr.aria-label]="'Add ' + item.code + ' to the claim'"
                        (click)="add(item)"
                      >
                        Add to claim
                      </button>
                    }
                  </li>
                }
              </ul>
              <p class="hint" role="status">
                @if (added().size > 0) {
                  Choose <strong>Reprice claim</strong> at the top to include what you added.
                } @else {
                  Found by Breaking B's code search, not written by AI.
                }
              </p>
            }
            @if (a.priceAgain; as w) {
              <div class="again">
                <h4>Priced again for this answer: line {{ w.line }}, {{ changed(w.changes) }}</h4>
                <p class="hint">Calculated by Breaking B, not by AI.</p>
                @if (w.result; as r) {
                  @for (l of linesOf(r, w.line); track l.id) {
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
            @if (sources().length > 0) {
              <h4 class="general">Sources</h4>
              <ol class="citations" aria-label="Sources">
                @for (c of sources(); track c.id) {
                  <li [id]="'cite-' + c.id">
                    @if ((c.kind === 'document' || c.kind === 'finding') && c.url) {
                      <a [href]="c.url" target="_blank" rel="noopener noreferrer">{{
                        c.title
                      }}</a>{{ place(c) }}
                    } @else {
                      {{ c.title }}{{ place(c) }}
                    }
                  </li>
                }
              </ol>
            }
          </div>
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
  private readonly worksheet = inject(WorksheetStore);
  protected readonly account = inject(AccountService);
  private slow: ReturnType<typeof setTimeout> | undefined;
  /** A general question on its way, the last one chosen. */
  private coming: { readonly id: string; readonly reply: Subscription } | null = null;
  /** The written answers read so far: they never change. */
  private readonly written = new Map<string, Schemas['AnswerResponse']>();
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
  /** The question being answered, and what is happening. */
  protected readonly busy = signal<{
    readonly question: string;
    readonly doing: string;
  } | null>(null);
  protected readonly asked = signal('');
  /** Cleared when another estimate is shown: an answer belongs to the estimate it was asked about. */
  protected readonly problem = linkedSignal<Schemas['PriceRequestBody'], string>({
    source: this.request,
    computation: () => '',
  });
  protected readonly answer = linkedSignal<
    Schemas['PriceRequestBody'],
    Schemas['AnswerResponse'] | null
  >({ source: this.request, computation: () => null });
  /** The codes added from this answer, with the line each became. */
  protected readonly added = linkedSignal<
    Schemas['AnswerResponse'] | null,
    ReadonlyMap<string, number>
  >({ source: this.answer, computation: () => new Map() });
  /** The sources listed: the codes have a list of their own. */
  protected readonly sources = computed(() =>
    (this.answer()?.citations ?? []).filter((c) => c.kind !== 'code'),
  );

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      clearTimeout(this.slow);
      this.coming?.reply.unsubscribe();
    });
  }

  /** A sentence without its last word, which stays on one line with the source numbers after it. */
  protected start(text: string): string {
    return text.slice(0, text.lastIndexOf(' ') + 1);
  }

  protected lastWord(text: string): string {
    return text.slice(text.lastIndexOf(' ') + 1);
  }

  /** Where in a document a source is, after its title. */
  protected place(c: Schemas['CitationBody']): string {
    const section = c.section ? `, ${c.section}` : '';
    const last = c.lastPage && c.lastPage !== c.firstPage ? `–${String(c.lastPage)}` : '';
    return c.firstPage ? `${section}, page ${String(c.firstPage)}${last}` : section;
  }

  protected ask(): void {
    const question = this.question().trim();
    this.stopGeneral();
    this.send({
      question,
      request: this.request(),
      bundleId: this.bundleId(),
      line: this.chosenLine(),
    });
  }

  /**
   * A written answer comes at once, so it takes the place of the one shown, with nothing in between: the answer already
   * shown stays until then, choosing the same question again changes nothing, and only the last one chosen counts.
   */
  protected askGeneral(q: { readonly id: string; readonly text: string }): void {
    if (this.coming ? this.coming.id === q.id : this.answer() !== null && this.asked() === q.text) {
      return;
    }
    this.stopGeneral();
    const show = (a: Schemas['AnswerResponse']) => {
      this.busy.set(null);
      this.problem.set('');
      this.asked.set(q.text);
      this.answer.set(a);
    };
    const known = this.written.get(q.id);
    if (known) {
      show(known);
      return;
    }
    // Only a slow connection gets to see the working card.
    this.slow = setTimeout(() => {
      this.problem.set('');
      this.answer.set(null);
      this.busy.set({ question: q.text, doing: 'Getting the answer…' });
    }, noticeable);
    const reply = this.api.ask({ questionId: q.id }).subscribe({
      next: (a) => {
        this.stopGeneral();
        this.written.set(q.id, a);
        show(a);
      },
      error: (error: unknown) => {
        this.stopGeneral();
        this.busy.set(null);
        this.answer.set(null);
        this.problem.set(aiProblem(error));
      },
    });
    if (!reply.closed) {
      this.coming = { id: q.id, reply };
    }
  }

  private stopGeneral(): void {
    clearTimeout(this.slow);
    this.coming?.reply.unsubscribe();
    this.coming = null;
  }

  protected add(item: Schemas['SearchItem']): void {
    this.worksheet.addFromSearch(item);
    const lines = this.worksheet.worksheet().lines.map((l) => l.code.trim().toUpperCase());
    this.added.update((a) => new Map(a).set(item.code, lines.lastIndexOf(item.code) + 1));
  }

  /** The sources a sentence cites, without its codes. */
  protected cited(ids: readonly string[]): string[] {
    return ids.filter((id) => this.number(id) > 0);
  }

  /** Source numbers in the order the answer lists them; 0 for what is not listed. */
  protected number(id: string): number {
    return this.sources().findIndex((c) => c.id === id) + 1;
  }

  /** The asked line of a claim priced again. */
  protected linesOf(r: Schemas['PriceResponse'], line: string): Schemas['LineBodyResult'][] {
    return r.lines.filter((l) => l.id === line);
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
      c.dateOfService &&
        `date of service ${c.dateOfService.replace(/^(\d+)-(\d+)-(\d+)$/, '$2/$3/$1')}`,
      c.modifiers && `modifiers ${c.modifiers.join(' ') || 'none'}`,
      c.units && `units ${c.units}`,
      c.setting && `setting ${c.setting}`,
      c.rentalMonth != null && `rental month ${String(c.rentalMonth)}`,
    ]
      .filter(Boolean)
      .join(', ');
  }

  private send(body: Schemas['QuestionBody'] & { readonly question: string }): void {
    const { question } = body;
    this.busy.set({ question, doing: 'Reading your estimate and CMS documents…' });
    this.asked.set(question);
    this.problem.set('');
    this.answer.set(null);
    this.slow = setTimeout(() => {
      this.busy.set({
        question,
        doing: this.account.webLookupOn()
          ? 'Still looking. This can include a search of CMS and Medicare contractor websites…'
          : 'Still working on your answer…',
      });
    }, patience);
    const done = () => {
      clearTimeout(this.slow);
      this.busy.set(null);
    };
    this.api.ask(body).subscribe({
      next: (a) => {
        done();
        this.answer.set(a);
      },
      error: (error: unknown) => {
        done();
        this.problem.set(aiProblem(error));
      },
    });
  }
}
