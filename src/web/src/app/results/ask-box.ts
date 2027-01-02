import {
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  input,
  linkedSignal,
  output,
  signal,
  untracked,
} from '@angular/core';
import type { Subscription } from 'rxjs';
import { Api, aiProblem, type Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { uncover } from '../shared/bring-into-view';
import { Status } from '../shared/status';
import { WorkingCard } from '../shared/working-card';
import { WorksheetStore } from '../worksheet/worksheet-store';
import { payeeOf } from './step-links';
import {
  amountKinds,
  amountName,
  denialOf,
  dollars,
  fillsText,
  lineNames,
  listing,
  rateName,
  scenarioName,
  systemName,
  whyNoAmount,
  type Estimate,
  type Line,
} from './view';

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

/** Suggested first for lines that could not be priced, or with an amount missing (AI-01, ADR 0045). */
export const unpricedQuestions = (what: string): readonly string[] => [
  `Why couldn't ${what} be priced?`,
  `What would it take to price ${what === 'this' ? 'it' : what === 'these lines' ? 'them' : what}?`,
];
export const partialQuestions: readonly string[] = ['Why is an amount missing?'];

/** How long an answer takes before the wait is explained again. */
const patience = 8_000;

/** How long a written answer may take, in milliseconds, before its card says that it is coming. */
const noticeable = 500;

/**
 * **Ask about this price** (AI-01, RES-03): a question about any or all lines of the result shown, answered from their
 * calculation traces, reasons, labels and checks, and CMS documents, each fact with its citations and interpretation
 * labeled. It is offered for a line that could not be priced too, to say why (ADR 0045). A result priced from an upload
 * gets the general questions only (BULK-08, WS-05). A changed price the answer needed comes from the engine, with
 * its own amounts, and a code it needed from Breaking B's own search, to add to the claim. The general questions have
 * written answers, without AI. While it works, the answer's card is open, with light moving along its edge.
 */
@Component({
  selector: 'app-ask-box',
  imports: [Status, WorkingCard],
  styleUrl: './ask-box.scss',
  template: `
    <section class="ask" aria-labelledby="ask-heading">
      <h3 id="ask-heading">Ask about this price</h3>
      @if (!uploadMarked()) {
        <p class="hint">
          Ask questions to learn more about this result, such as why a line could or couldn't be
          priced and what you can do next. Answers cite Breaking B's calculation, its reasons and
          CMS documents. AI never sets a price. Your question is sent to AI as typed, with the
          claim's codes and amounts, so leave out patient details.
        </p>
      }
      @if (!uploadMarked() && account.webLookupOn()) {
        <p class="hint">
          If nothing here answers your question, CMS and Medicare contractor websites are searched
          (paid lookup). Only your question and the code it is about are sent there.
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
        <div class="field">
          <label for="ask-question"
            >Ask a question{{ lineIds().length > 1 ? ' about the claim or any line' : '' }}</label
          >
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
          This claim has details from an uploaded file, so only these general questions can be
          asked. They are answered without AI.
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
          <app-working-card [asked]="b.question" [doing]="b.doing" />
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
                Nothing here answered this, so CMS and Medicare contractor websites were searched
                for “{{ a.searchedFor ?? asked() }}”.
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
                    <button
                      type="button"
                      class="link"
                      [attr.aria-label]="'Source [' + number(c) + ']'"
                      (click)="point(c)"
                    >
                      [{{ number(c) }}]
                    </button>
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
                    @if (lineOf().get(item.code); as line) {
                      <app-status kind="good"
                        >{{ added().has(item.code) ? 'Added as' : 'Already on' }} line
                        {{ line }}</app-status
                      >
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
                <h4>
                  Priced again for this answer: {{ lineNames(changedLines(w)) }},
                  {{ changed(w.changes) }}
                </h4>
                <p class="hint">Calculated by Breaking B, not by AI.</p>
                @if (w.result; as r) {
                  @for (l of linesOf(r, changedLines(w)); track l.id) {
                    @if (changedLines(w).length > 1) {
                      <h5>Line {{ l.id }}: {{ l.input.code }}</h5>
                    }
                    @for (e of l.estimates; track $index) {
                      @if (estimateName(l, e); as name) {
                        <p class="which">{{ name }}</p>
                      }
                      @if (denialOf(e); as why) {
                        <p class="which">{{ why }}</p>
                      } @else if (shownKinds(e).length === 0) {
                        <p class="which">{{ whyNoAmount(l, e).text }}</p>
                      }
                      <dl>
                        @for (kind of shownKinds(e); track kind[0]) {
                          <dt>{{ kind[0] }}</dt>
                          <dd>{{ kind[1] }}</dd>
                        }
                      </dl>
                    } @empty {
                      <p class="which">{{ whyNoAmount(l).text }}</p>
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
                  <li
                    [id]="'cite-' + c.id"
                    tabindex="-1"
                    [class.pointed]="pointed() === c.id"
                    [attr.aria-current]="pointed() === c.id || null"
                  >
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
      @if ((answer() || problem()) && missing(); as text) {
        <p class="hint">
          Breaking B is missing {{ text }}, so an answer may need a web lookup.
          <button type="button" class="link" (click)="lookup.emit(lookups())">
            Look it up on the web · Paid lookup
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

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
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
    const [all, unpriced] = [this.lineIds(), this.unpricedLines()];
    if (unpriced.length === all.length && all.length > 0) {
      return unpricedQuestions(all.length === 1 ? 'this' : 'these lines');
    }
    return [
      ...(unpriced.length > 0 ? unpricedQuestions(lineNames(unpriced).toLowerCase()) : []),
      ...(this.partialLines().length > 0 ? partialQuestions : []),
      ...suggestedQuestions,
    ];
  });
  /** What a web lookup could fill, by line; empty for upload-marked estimates (BULK-08). */
  protected readonly missing = computed(() =>
    this.uploadMarked()
      ? ''
      : listing(
          this.lookups().map((l) => `the ${fillsText(l.fields ?? [])} for line ${l.line ?? ''}`),
        ),
  );
  protected readonly lineNames = (ids: readonly string[]) => lineNames(ids).toLowerCase();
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
  /** The source a number in the answer was pressed for, marked in the list until another is. */
  protected readonly pointed = linkedSignal<Schemas['AnswerResponse'] | null, string>({
    source: this.answer,
    computation: () => '',
  });
  /** The codes added from this answer. */
  protected readonly added = linkedSignal<Schemas['AnswerResponse'] | null, ReadonlySet<string>>({
    source: this.answer,
    computation: () => new Set(),
  });
  /** The claim's codes, with the last line of each: one already there is not offered again. */
  protected readonly lineOf = computed(
    () =>
      new Map(this.worksheet.worksheet().lines.map((l, i) => [l.code.trim().toUpperCase(), i + 1])),
  );
  /** The sources listed: the codes have a list of their own. */
  protected readonly sources = computed(() =>
    (this.answer()?.citations ?? []).filter((c) => c.kind !== 'code'),
  );

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.stopGeneral();
      this.sent?.unsubscribe();
    });
    // An answer on its way is about the estimate it was asked about: once another is shown, it is not waited for.
    effect(() => {
      this.request();
      untracked(() => {
        if (this.sent && !this.sent.closed) {
          this.sent.unsubscribe();
          clearTimeout(this.slow);
          this.busy.set(null);
        }
      });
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
    this.added.update((a) => new Set(a).add(item.code));
  }

  /** The sources a sentence cites, without its codes. */
  protected cited(ids: readonly string[]): string[] {
    return ids.filter((id) => this.number(id) > 0);
  }

  /** Marks a source in the list and moves to it; the page scrolls only where the source is out of sight. */
  protected point(id: string): void {
    this.pointed.set(id);
    const source = this.host.nativeElement.querySelector<HTMLElement>(`#cite-${id}`);
    source?.focus({ preventScroll: true });
    source?.scrollIntoView({ block: 'nearest' });
    uncover(source);
  }

  /** Source numbers in the order the answer lists them; 0 for what is not listed. */
  protected number(id: string): number {
    return this.sources().findIndex((c) => c.id === id) + 1;
  }

  /** The lines priced again, and what they came to. */
  protected changedLines(w: Schemas['WhatIfBody']): readonly string[] {
    return w.lines?.length ? w.lines : [w.line];
  }

  protected linesOf(r: Schemas['PriceResponse'], lines: readonly string[]): Line[] {
    return r.lines.filter((l) => lines.includes(l.id));
  }

  /** Which of a line's estimates one is, where there are several: who is paid, and for which setting or clinician. */
  protected estimateName(line: Line, e: Estimate): string {
    return line.estimates.length < 2
      ? ''
      : [
          systemName(e.paymentSystem),
          payeeOf(e) && `paid to the ${payeeOf(e)}`,
          rateName(e.setting, e.qpStatus),
        ]
          .filter(Boolean)
          .join(', ');
  }

  protected readonly denialOf = denialOf;
  protected readonly whyNoAmount = whyNoAmount;

  /** The amounts of an estimate priced again, by name, in the usual order: one for each deductible case left open. */
  protected shownKinds(e: Estimate): [string, string][] {
    const shown: [string, string][] = [];
    for (const kind of amountKinds) {
      const amount = e.amounts[kind] as Schemas['AmountBody'] | undefined;
      if (amount?.status === 'available' && amount.value) {
        shown.push([amountName(kind), dollars(amount.value)]);
      }
      for (const s of (amount?.status === 'scenarios' && amount.scenarios) || []) {
        const when = scenarioName(s.deductible);
        shown.push([
          `${amountName(kind)}, ${when.charAt(0).toLowerCase()}${when.slice(1)}`,
          dollars(s.value),
        ]);
      }
    }
    return shown;
  }

  /** What the answer changed to price again, in words. */
  protected changed(c: Schemas['WhatIfChanges']): string {
    return [
      c.dateOfService &&
        `date of service ${c.dateOfService.replace(/^(\d+)-(\d+)-(\d+)$/, '$2/$3/$1')}`,
      c.modifiers &&
        `modifiers ${[...c.modifiers, c.otherModifiers ? `${String(c.otherModifiers)} other` : ''].filter(Boolean).join(' and ') || 'none'}`,
      c.units && `units ${c.units}`,
      c.setting && `setting ${c.setting}`,
      c.rentalMonth != null && `rental month ${String(c.rentalMonth)}`,
    ]
      .filter(Boolean)
      .join(', ');
  }

  /** The question about this estimate that is being answered. */
  private sent: Subscription | null = null;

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
    this.sent = this.api.ask(body).subscribe({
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
