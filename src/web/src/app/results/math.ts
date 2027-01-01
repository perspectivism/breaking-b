import { NgTemplateOutlet } from '@angular/common';
import {
  Component,
  DOCUMENT,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import type { Schemas } from '../api/api';
import { GlossaryService } from '../core/glossary';
import { Term } from '../shared/term';
import { Citation } from './citation';
import { type CitationState, RuleNames, Sources } from './sources';
import { releaseText, sourceText } from '../shared/source-text';
import { bringIntoView } from '../shared/bring-into-view';
import { claimOf, estimateOf, StepLinks } from './step-links';
import { type Equation, type NumberToken, type Token, shortMath } from './short-math';
import { between, hasOutcome, phrase, roundedTo, scenarioName, shown } from './view';

type Step = Schemas['StepBody'];
type Value = Schemas['ValueBody'] | Schemas['FactBody'];

/** A value in the math: its step, whether it is an input or a fact, and its position. */
interface Linked {
  readonly id: string;
  readonly step: Step;
  readonly value: Value;
}

/** A file row the calculation used, with the values taken from it (EXP-03). */
interface FileRow {
  readonly sourceId: string;
  readonly file: string;
  readonly row: string;
  readonly values: readonly Linked[];
}

/**
 * The math (EXP-01, EXP-03, EXP-10): first one equation for each change to the amount, then, one click away, every step.
 * Each number is a button that opens where it came from right under its equation; the rows used from Medicare's files
 * follow, each value leading back to its number.
 */
@Component({
  selector: 'app-math',
  imports: [Citation, NgTemplateOutlet, Term],
  styleUrl: './math.scss',
  template: `
    <div class="math" role="group" [attr.aria-label]="'The math, ' + label()">
      @if (!full()) {
        @if (facts().length > 0) {
          <p class="facts">
            Based on
            @for (link of facts(); track link.id) {
              <ng-container
                [ngTemplateOutlet]="number"
                [ngTemplateOutletContext]="{
                  $implicit: link,
                  text: shown(link.value),
                  named: true,
                }"
              />
            }
          </p>
          @if (openIn(facts()); as link) {
            <ng-container
              [ngTemplateOutlet]="origin"
              [ngTemplateOutletContext]="{ $implicit: link }"
            />
          }
        }
        @for (part of parts(); track part.case) {
          <section class="part">
            <h4>{{ part.title }}</h4>
            <ol class="equations">
              @for (e of part.equations; track e.step.step) {
                <li>
                  <p class="name">
                    @if (glossary.find(e.name)) {
                      <app-term [term]="e.name">{{ e.name }}</app-term>
                    } @else {
                      {{ e.name }}
                    }
                  </p>
                  <p class="numbers">
                    @for (token of e.tokens; track $index) {
                      @if (text(token); as t) {
                        <span class="operator">{{ t }}</span>
                      } @else if (numberOf(token); as n) {
                        @if (n.derived) {
                          <span class="derived">{{ n.text }}</span>
                        } @else {
                          <ng-container
                            [ngTemplateOutlet]="number"
                            [ngTemplateOutletContext]="{
                              $implicit: linked(n.step, 'i', n.index),
                              text: n.text,
                            }"
                          />
                        }
                      }
                    }
                    @if (e.tokens.length > 1 || e.result !== first(e)) {
                      <span class="outcome"
                        >{{ e.cut ? '≈' : '=' }}&nbsp;<strong class="result">{{
                          e.result
                        }}</strong></span
                      >
                      @if (e.step.roundedToCents) {
                        <span class="rounded">rounded to cents</span>
                      } @else if (roundedTo(e.step); as places) {
                        <span class="rounded">rounded to {{ places }}</span>
                      }
                    }
                  </p>
                  <p class="formula">{{ e.words }}</p>
                  @if (openIn(literals(e)); as link) {
                    <ng-container
                      [ngTemplateOutlet]="origin"
                      [ngTemplateOutletContext]="{ $implicit: link }"
                    />
                  }
                </li>
              }
            </ol>
          </section>
        }
      } @else {
        <ol class="steps" [attr.aria-label]="'Every step, ' + label()">
          @for (step of trace(); track step.step) {
            <li [id]="stepId(step.step)" tabindex="-1">
              @if (starts($index)) {
                <h4>
                  {{ rules.name(step.rule) }}
                  @if (step.case) {
                    <span class="case">{{ scenarioName(step.case) }}</span>
                  }
                </h4>
              }
              <!-- The formula with names, then the same with the numbers, each linked to where it came from. -->
              <p class="formula">
                <span class="number">{{ step.step }}</span>
                {{ step.result.name }} =
                {{ step.operation === 'take' ? step.inputs[0]?.name : step.formula }}
              </p>
              <p class="numbers">
                @if (word(step.operation); as w) {
                  <span class="operator">{{ w }}</span>
                }
                @for (value of step.inputs; track $index) {
                  @if (!$first) {
                    <span class="operator">{{ between(step.operation) }}</span>
                  }
                  <ng-container
                    [ngTemplateOutlet]="number"
                    [ngTemplateOutletContext]="{
                      $implicit: linked(step, 'i', $index),
                      text: shown(value),
                    }"
                  />
                }
                @if (hasOutcome(step)) {
                  <!-- One flex item, so "=" never wraps away from the result. -->
                  <span class="outcome"
                    >=&nbsp;<strong class="result">{{ shown(step.result) }}</strong></span
                  >
                }
                @if (step.roundedToCents) {
                  <span class="rounded">rounded to cents</span>
                }
                @if (roundedTo(step); as places) {
                  <span class="rounded">rounded to {{ places }}</span>
                }
              </p>
              @if (step.facts.length > 0) {
                <p class="facts">
                  Based on
                  @for (fact of step.facts; track $index) {
                    <ng-container
                      [ngTemplateOutlet]="number"
                      [ngTemplateOutletContext]="{
                        $implicit: linked(step, 'f', $index),
                        text: shown(fact),
                        named: true,
                      }"
                    />
                  }
                </p>
              }
              @if (openIn(ofStep(step)); as link) {
                <ng-container
                  [ngTemplateOutlet]="origin"
                  [ngTemplateOutletContext]="{ $implicit: link }"
                />
              }
            </li>
          }
        </ol>
      }
      <div class="more">
        <button type="button" [attr.aria-pressed]="full()" (click)="full.set(!full())">
          {{ full() ? 'Show the short version' : 'Show every step (' + trace().length + ')' }}
        </button>
      </div>
      @if (rows().length > 0) {
        <details class="files">
          <summary>Rows used from Medicare’s files ({{ rows().length }})</summary>
          @for (row of rows(); track row.sourceId + row.file + row.row) {
            @let citation = sources.citation(row.sourceId)();
            <table>
              <caption>
                {{
                  short(row.file)
                }}, row
                {{
                  row.row
                }}
              </caption>
              <thead>
                <tr>
                  <th scope="col">Field as published</th>
                  <th scope="col">Position</th>
                  <th scope="col">Value used</th>
                </tr>
              </thead>
              <tbody>
                @for (link of row.values; track link.id) {
                  @let field = fieldOf(citation, link.value.source);
                  <tr [class.selected]="selected() === link.id">
                    <th scope="row">{{ field?.publishedName ?? link.value.source.field }}</th>
                    <td>{{ position(field) }}</td>
                    <td>
                      <button
                        type="button"
                        class="value"
                        [class.amount]="amount.test(shown(link.value))"
                        [attr.aria-label]="shown(link.value) + ', step ' + link.step.step"
                        (click)="go(link.id)"
                      >
                        {{ shown(link.value) }}
                      </button>
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          }
        </details>
      }
    </div>
    <!-- A number, or a fact with its name: pressing it opens where it came from, and again closes it (EXP-10). -->
    <ng-template #number let-link let-text="text" let-named="named">
      <button
        type="button"
        class="value"
        [id]="link.id"
        [class.selected]="selected() === link.id"
        [attr.aria-expanded]="selected() === link.id"
        [attr.aria-label]="link.value.name + ' ' + text"
        [attr.aria-describedby]="link.id + '-source'"
        (click)="select(link.id)"
      >
        @if (named) {
          <span class="name">{{ link.value.name }}</span>
        }
        {{ text }}
      </button>
      <span hidden [id]="link.id + '-source'">{{ describe(link.value) }}</span>
    </ng-template>
    <!-- Where the chosen number came from: what a reader checks first, then the file's particulars, folded. -->
    <ng-template #origin let-link>
      @let source = link.value.source;
      <section class="origin" [attr.aria-label]="'Where ' + link.value.name + ' came from'">
        <p>
          <strong>{{ link.value.name }}</strong>
          {{ shown(link.value) }}
        </p>
        @switch (source.kind) {
          @case ('file') {
            <p>
              {{ release(source) }}. Field {{ published(source) }}, row {{ source.row }} of
              {{ short(source.file ?? '') }}.
            </p>
            @if (source.method) {
              <p>{{ source.method }}</p>
            }
            @if (source.sourceId) {
              @if (page(source.sourceId); as url) {
                <p>
                  <a [href]="url" rel="noopener noreferrer" target="_blank"
                    >Open the file at its publisher</a
                  >
                </p>
              }
              <details>
                <summary>File details and archived copy</summary>
                <app-citation [sourceId]="source.sourceId" />
              </details>
            }
          }
          @case ('input') {
            @if (source.input === 'reportedAllowed') {
              <p>Medicare reported this allowed amount on the 835 (B6).</p>
            } @else if (source.input === 'reportedDeductible') {
              <p>Medicare reported this deductible on the 835 (PR-1).</p>
            } @else if (source.input === 'reportedCoinsurance') {
              <p>Medicare reported this coinsurance on the 835 (PR-2).</p>
            } @else {
              <p>{{ entries() }}: {{ source.input }}.</p>
            }
          }
          @case ('step') {
            <p>Calculated in step {{ source.step }}{{ whose(source) }}.</p>
            <button type="button" (click)="goToStep(source)">
              Go to step {{ source.step }}{{ whose(source) }}
            </button>
          }
          @case ('policy') {
            <p>
              {{ source.title ?? source.name }}
              @if (source.retrieved) {
                <span class="hint">Checked {{ source.retrieved }}</span>
              }
            </p>
            @if (source.url) {
              <a [href]="source.url" rel="noopener noreferrer" target="_blank">Open the source</a>
            }
          }
          @default {
            <p>{{ describe(link.value) }}</p>
          }
        }
      </section>
    </ng-template>
  `,
})
export class TheMath {
  readonly trace = input.required<readonly Step[]>();
  /** Unique on the page: prefixes every ID. */
  readonly key = input.required<string>();
  readonly label = input.required<string>();
  /** The line, and which of its estimates, that a number of another estimate may lead to. */
  readonly line = input('');
  readonly of = input('');
  /** Where the entries came from. */
  readonly entries = input('Your entry in the worksheet');

  private readonly steps = inject(StepLinks);
  protected readonly rules = inject(RuleNames);
  protected readonly glossary = inject(GlossaryService);
  protected readonly sources = inject(Sources);
  protected readonly selected = signal<string | null>(null);
  /** Every step, as the engine worked it out, instead of one equation for each change. */
  protected readonly full = signal(false);
  protected readonly parts = computed(() => shortMath(this.trace()));
  protected readonly scenarioName = scenarioName;
  protected readonly roundedTo = roundedTo;
  protected readonly shown = shown;

  constructor() {
    effect(() => {
      const asked = this.steps.asked();
      if (asked && asked.line === this.line() && asked.of === this.of()) {
        untracked(() => {
          this.steps.asked.set(null);
          this.show(asked.step);
        });
      }
    });
  }

  /** Whether a step starts a rule or a deductible case, so its title is said once for the steps under it. */
  protected starts(index: number): boolean {
    const step = this.trace()[index];
    const before = this.trace()[index - 1] as Step | undefined;
    return before?.rule !== step.rule || (before.case ?? null) !== (step.case ?? null);
  }

  protected text(token: Token): string | null {
    return typeof token === 'string' ? token : null;
  }

  protected numberOf(token: Token): NumberToken | null {
    return typeof token === 'string' ? null : token;
  }

  /** An equation's first number, as written. */
  protected first(e: Equation): string {
    const token = e.tokens[0];
    return typeof token === 'string' ? token : token.text;
  }

  /** The numbers of an equation that have a source of their own. */
  protected literals(e: Equation): Linked[] {
    return e.tokens.flatMap((t) =>
      typeof t === 'string' || t.derived ? [] : [this.linked(t.step, 'i', t.index)],
    );
  }

  protected ofStep(step: Step): Linked[] {
    return [
      ...step.inputs.map((_, i) => this.linked(step, 'i', i)),
      ...step.facts.map((_, i) => this.linked(step, 'f', i)),
    ];
  }

  /** What the calculation rests on besides numbers, such as the hospital, each once. */
  protected readonly facts = computed(() => {
    const seen = new Map<string, Linked>();
    for (const link of this.links().values()) {
      const k = `${link.value.name}|${link.value.value}`;
      if (!('format' in link.value) && !seen.has(k)) {
        seen.set(k, link);
      }
    }
    return [...seen.values()];
  });

  /** The chosen number, when it is one of these. */
  protected openIn(links: readonly Linked[]): Linked | null {
    return links.find((l) => l.id === this.selected()) ?? null;
  }

  protected readonly word = phrase;
  protected readonly between = between;
  protected readonly hasOutcome = hasOutcome;
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);

  private readonly links = computed(() => {
    const all = new Map<string, Linked>();
    for (const step of this.trace()) {
      step.inputs.forEach((value, i) => {
        const id = this.valueId(step, 'i', i);
        all.set(id, { id, step, value });
      });
      step.facts.forEach((value, i) => {
        const id = this.valueId(step, 'f', i);
        all.set(id, { id, step, value });
      });
    }
    return all;
  });

  protected readonly rows = computed(() => {
    const rows = new Map<string, FileRow>();
    for (const link of this.links().values()) {
      const s = link.value.source;
      if (s.kind !== 'file' || !s.sourceId) {
        continue;
      }
      const k = [s.sourceId, s.file, String(s.row)].join('|');
      const had = rows.get(k);
      const values = had?.values ?? [];
      // Each field once per row: the first value taken from it.
      rows.set(k, {
        sourceId: s.sourceId,
        file: s.file ?? '',
        row: String(s.row ?? ''),
        values: values.some((v) => v.value.source.field === s.field) ? values : [...values, link],
      });
    }
    return [...rows.values()];
  });

  protected stepId(step: number | string): string {
    return `${this.key()}-step-${String(step)}`;
  }

  protected linked(step: Step, kind: 'i' | 'f', index: number): Linked {
    const id = this.valueId(step, kind, index);
    return (
      this.links().get(id) ?? {
        id,
        step,
        value: kind === 'i' ? step.inputs[index] : step.facts[index],
      }
    );
  }

  protected describe(value: Value): string {
    return sourceText(value.source, (n) => {
      const step = this.trace().find((s) => Number(s.step) === n);
      return step ? `Step ${String(n)}: ${step.result.name}` : `Step ${String(n)}`;
    });
  }

  protected select(id: string): void {
    this.selected.set(this.selected() === id ? null : id);
  }

  /** From a file's row to the number taken from it, in every step when the short version does not write it. */
  protected go(id: string): void {
    this.selected.set(id);
    if (!this.document.getElementById(id)) {
      this.full.set(true);
    }
    afterNextRender(
      () => {
        this.document.getElementById(id)?.focus();
      },
      { injector: this.injector },
    );
  }

  /** The dataset and release a file is of, and the dates it is effective for. */
  protected release(source: Schemas['SourceBody']): string {
    return releaseText(source.title, source.dataset, source.release, source.effective);
  }

  /** A file's name without the folders of its archive. */
  protected short(file: string): string {
    return file.split('/').at(-1) ?? file;
  }

  /** Where the publisher has the file, once its citation is read. */
  protected page(sourceId: string): string | null {
    const citation = this.sources.citation(sourceId)();
    return citation.kind === 'loaded' ? (citation.source.url ?? citation.source.landingPage) : null;
  }

  /** Every step opens for it, since the short version writes few of them; a step of another line is that line's to open. */
  protected goToStep(source: Schemas['SourceBody']): void {
    const step = String(source.step ?? '');
    if (source.line) {
      this.steps.asked.set({
        line: source.line,
        of: source.estimate ? estimateOf(source.estimate) : this.of(),
        step,
      });
      return;
    }
    this.show(step);
  }

  /** Whose math a step is in, when not this one's: a line's, and the claim it is on when that is another (PS-04). */
  protected whose(source: Schemas['SourceBody']): string {
    if (!source.line) {
      return '';
    }
    const claim = source.estimate ? claimOf(source.estimate) : '';
    const [paymentSystem, payee] = this.of().split('|');
    const other = claim !== '' && claim !== claimOf({ paymentSystem, payee });
    return ` of line ${source.line}${other ? ` on ${claim}` : ''}`;
  }

  private show(step: string): void {
    this.full.set(true);
    setTimeout(() => {
      bringIntoView(this.document.getElementById(this.stepId(step)));
    });
  }

  protected published(source: Schemas['SourceBody']): string {
    const citation = source.sourceId ? this.sources.citation(source.sourceId)() : null;
    const field = this.fieldOf(citation, source);
    return field ? `"${field.publishedName}" (${this.position(field)})` : `"${source.field ?? ''}"`;
  }

  protected fieldOf(
    citation: CitationState | null,
    source: Schemas['SourceBody'],
  ): Schemas['SourceField'] | null {
    if (citation?.kind !== 'loaded') {
      return null;
    }
    return (
      citation.source.fields.find((f) => f.member === source.file && f.field === source.field) ??
      citation.source.fields.find((f) => f.field === source.field) ??
      null
    );
  }

  /** An amount, a factor or a percentage, rather than a name or a list. */
  protected readonly amount = /^[−$]*[\d,.]+%?$/;

  protected position(field: Schemas['SourceField'] | null): string {
    if (!field) {
      return '';
    }
    if (field.column) {
      return `column ${field.column}`;
    }
    if (field.start !== null && field.length !== null) {
      const start = Number(field.start);
      return `characters ${String(start)} to ${String(start + Number(field.length) - 1)}`;
    }
    return '';
  }

  private valueId(step: Step, kind: 'i' | 'f', index: number): string {
    return `${this.key()}-s${String(step.step)}-${kind}${String(index)}`;
  }
}
