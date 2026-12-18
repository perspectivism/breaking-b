import {
  Component,
  DOCUMENT,
  ElementRef,
  computed,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import type { Schemas } from '../api/api';
import { GlossaryService } from '../core/glossary';
import { Term } from '../shared/term';
import { Citation } from './citation';
import { type CitationState, RuleNames, Sources } from './sources';
import { sourceText } from '../shared/source-text';
import { roundedTo, scenarioName, shown } from './view';

type Step = Schemas['StepBody'];
type Value = Schemas['ValueBody'] | Schemas['FactBody'];

/** A value in the math: its step, whether it is an input or a fact, and its position. */
interface Linked {
  readonly id: string;
  readonly step: Step;
  readonly value: Value;
}

/** A file row the calculation used, with the values taken from it (EXP-03 File rows). */
interface FileRow {
  readonly sourceId: string;
  readonly file: string;
  readonly row: string;
  readonly values: readonly Linked[];
}

/**
 * The step-by-step math with its evidence (EXP-01, EXP-03, EXP-10): each substituted value is a button linked to
 * the evidence for it, and the evidence links back; both ends are outlined, focus moves only on request, and each
 * value's source is its accessible description.
 */
@Component({
  selector: 'app-math',
  imports: [Citation, Term],
  styleUrl: './math.scss',
  template: `
    <div class="math">
      <ol class="steps" [attr.aria-label]="'The math, ' + label()">
        @for (step of trace(); track step.step) {
          <li [id]="stepId(step.step)" tabindex="-1">
            <p class="rule">
              <span class="number">{{ step.step }}</span>
              <!-- A title that is a glossary term opens it; other terms follow the formula, each once. -->
              @if (glossary.find(rules.name(step.rule))) {
                <app-term [term]="rules.name(step.rule)">{{ rules.name(step.rule) }}</app-term>
              } @else {
                {{ rules.name(step.rule) }}
              }
              @if (step.case) {
                <span class="case">{{ scenarioName(step.case) }}</span>
              }
            </p>
            <!-- The formula with names, then the same formula with the numbers, each number linked to its evidence
                 (EXP-01, EXP-10); a step that only takes a value says so on one line. -->
            <p class="formula">
              @if (!same(step.result.name, rules.name(step.rule))) {
                {{ step.result.name }} =
              }
              {{ step.operation === 'take' ? step.inputs[0]?.name : step.formula }}
            </p>
            @if (terms(step); as found) {
              @if (found.length > 0) {
                <p class="terms">
                  @for (term of found; track term) {
                    <app-term [term]="term">{{ term }}</app-term>
                  }
                </p>
              }
            }
            <p class="values">
              <span class="equals" aria-hidden="true">=</span>
              @if (word(step.operation); as w) {
                <span class="operator">{{ w }}</span>
              }
              @for (value of step.inputs; track $index) {
                @let link = linked(step, 'i', $index);
                @if (!$first) {
                  <span class="operator">{{ between(step.operation) }}</span>
                }
                <button
                  type="button"
                  class="value"
                  [id]="link.id"
                  [class.selected]="selected() === link.id"
                  [attr.aria-pressed]="selected() === link.id"
                  [attr.aria-label]="value.name + ' ' + shown(value)"
                  [attr.aria-describedby]="link.id + '-source'"
                  (click)="select(link.id)"
                >
                  {{ shown(value) }}
                </button>
                <span hidden [id]="link.id + '-source'">{{ describe(value) }}</span>
              }
              @if (step.operation !== 'take' || step.roundedToCents || roundedTo(step)) {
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
                  @let link = linked(step, 'f', $index);
                  <button
                    type="button"
                    class="value"
                    [id]="link.id"
                    [class.selected]="selected() === link.id"
                    [attr.aria-pressed]="selected() === link.id"
                    [attr.aria-describedby]="link.id + '-source'"
                    (click)="select(link.id)"
                  >
                    <span class="name">{{ fact.name }}</span> {{ shown(fact) }}
                  </button>
                  <span hidden [id]="link.id + '-source'">{{ describe(fact) }}</span>
                }
              </p>
            }
            <!-- How CMS sets a published amount the step takes, in words (ING-05); the price uses the amount. -->
            @for (method of methods(step); track method) {
              <p class="method">{{ method }}</p>
            }
          </li>
        }
      </ol>
      <section #evidence class="evidence" [attr.aria-labelledby]="key() + '-evidence'">
        <div class="evidence-head">
          <h4 [id]="key() + '-evidence'">Evidence</h4>
          <div class="views" role="group" aria-label="Evidence view">
            <button
              type="button"
              [attr.aria-pressed]="view() === 'summary'"
              (click)="view.set('summary')"
            >
              Summary
            </button>
            <button
              type="button"
              [attr.aria-pressed]="view() === 'rows'"
              (click)="view.set('rows')"
            >
              File rows
            </button>
          </div>
        </div>
        @if (view() === 'summary') {
          @if (chosen(); as link) {
            @let source = link.value.source;
            <button type="button" class="value selected back" (click)="focus(link.id)">
              <span class="name">{{ link.value.name }}</span> {{ shown(link.value) }}
              <span class="where">in step {{ link.step.step }}</span>
            </button>
            @switch (source.kind) {
              @case ('file') {
                <p>
                  {{ source.file }}, row {{ source.row }}, field
                  {{ published(source) }}
                </p>
                @if (source.sourceId) {
                  <app-citation [sourceId]="source.sourceId" />
                }
              }
              @case ('input') {
                <p>Your entry in the worksheet: {{ source.input }}.</p>
              }
              @case ('step') {
                <p>Calculated in step {{ source.step }}.</p>
                <button type="button" (click)="focusStep(source.step)">
                  Go to step {{ source.step }}
                </button>
              }
              @case ('policy') {
                <p>
                  {{ source.title ?? source.name }}
                  @if (source.retrieved) {
                    <span class="hint">Retrieved {{ source.retrieved }}</span>
                  }
                </p>
                @if (source.url) {
                  <a [href]="source.url" rel="noopener noreferrer" target="_blank"
                    >Open the source</a
                  >
                }
              }
              @default {
                <p>{{ describe(link.value) }}</p>
              }
            }
          } @else {
            <p class="hint">Choose a value in the math to see where it came from.</p>
          }
        } @else {
          @for (row of rows(); track row.sourceId + row.file + row.row) {
            @let citation = sources.citation(row.sourceId)();
            <table>
              <caption>
                {{
                  row.file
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
                        [attr.aria-label]="shown(link.value) + ', step ' + link.step.step"
                        (click)="select(link.id); focus(link.id)"
                      >
                        {{ shown(link.value) }}
                      </button>
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          } @empty {
            <p class="hint">No value in this calculation comes from a file.</p>
          }
        }
      </section>
    </div>
  `,
})
export class TheMath {
  readonly trace = input.required<readonly Step[]>();
  /** Unique on the page: prefixes every ID. */
  readonly key = input.required<string>();
  readonly label = input.required<string>();

  protected readonly rules = inject(RuleNames);
  protected readonly glossary = inject(GlossaryService);
  protected readonly sources = inject(Sources);
  protected readonly selected = signal<string | null>(null);
  protected readonly view = signal<'summary' | 'rows'>('summary');
  protected readonly scenarioName = scenarioName;
  protected readonly roundedTo = roundedTo;
  protected readonly shown = shown;

  /** Whether the result's name only repeats the step's title. */
  protected same(a: string, b: string): boolean {
    return a.toLowerCase() === b.toLowerCase();
  }

  /** The word before the numbers, for an operation written as a phrase. */
  protected word(operation: string): string | null {
    return operation === 'lesserOf' ? 'lesser of' : operation === 'greaterOf' ? 'greater of' : null;
  }

  /** What goes between two numbers, as the engine writes the formula with names (EXP-01). */
  protected between(operation: string): string {
    return (
      ({ add: '+', subtract: '−', multiply: '×', divide: '÷' } as Record<string, string>)[
        operation
      ] ?? 'and'
    );
  }
  private readonly document = inject(DOCUMENT);
  private readonly evidence = viewChild.required<ElementRef<HTMLElement>>('evidence');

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

  protected readonly chosen = computed(() => {
    const id = this.selected();
    return id ? (this.links().get(id) ?? null) : null;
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

  /** The glossary terms a step's factors name, each with its popover (EXP-04). */
  protected terms(step: Step): string[] {
    const names = [...step.inputs, ...step.facts, step.result].map((v) => v.name.toLowerCase());
    return (this.glossary.terms() ?? [])
      .map((t) => t.term)
      .filter((term) =>
        names.some((n) => n === term.toLowerCase() || n.startsWith(`${term.toLowerCase()} `)),
      )
      .filter((term) => term.toLowerCase() !== this.rules.name(step.rule).toLowerCase());
  }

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

  /** How CMS sets the published amounts a step uses, each once. */
  protected methods(step: Step): string[] {
    return [...new Set(step.inputs.flatMap((v) => (v.source.method ? [v.source.method] : [])))];
  }

  protected describe(value: Value): string {
    return sourceText(value.source, (n) => {
      const step = this.trace().find((s) => Number(s.step) === n);
      return step ? `Step ${String(n)}: ${step.result.name}` : `Step ${String(n)}`;
    });
  }

  protected select(id: string): void {
    this.selected.set(id);
    const panel = this.evidence().nativeElement;
    const box = panel.getBoundingClientRect();
    if (box.top > (this.document.defaultView?.innerHeight ?? 0) || box.bottom < 0) {
      panel.scrollIntoView({ block: 'nearest' });
    }
  }

  /** Moves focus to the value in the math: the other end of the link. */
  protected focus(id: string): void {
    this.document.getElementById(id)?.focus();
  }

  protected focusStep(step: number | string | null | undefined): void {
    this.document.getElementById(this.stepId(step ?? ''))?.focus();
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
