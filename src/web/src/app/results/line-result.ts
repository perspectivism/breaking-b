import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { estimateOf, StepLinks } from './step-links';
import type { Schemas } from '../api/api';
import { GlossaryService } from '../core/glossary';
import { Status } from '../shared/status';
import { Coverage } from './coverage';
import { Term } from '../shared/term';
import { TheMath } from './math';
import { RuleNames, Sources } from './sources';
import {
  amountKinds,
  amountName,
  calculation,
  cutBy,
  denialOf,
  dollars,
  rateText,
  referenceLabel,
  openSpan,
  scenarioName,
  spanText,
  systemName,
  totalKinds,
} from './view';
import { sourceText } from '../shared/source-text';

/**
 * One line's estimate (RES-06): its amounts with their sources (EXP-09), references beside it (PS-10, PS-11), the
 * charge review status (CHG-01), and the math one click away with **Copy calculation** (EXP-01, EXP-05).
 */
@Component({
  selector: 'app-line-result',
  imports: [Coverage, Status, TheMath, Term],
  styleUrl: './line-result.scss',
  template: `
    @let l = line();
    @let e = estimate();
    <article [attr.aria-labelledby]="key() + '-heading'">
      <h3 [id]="key() + '-heading'" tabindex="-1">
        Line {{ l.id }} <span class="code">{{ l.input.code }}</span>
        @for (m of l.input.modifiers ?? []; track $index) {
          <span class="code">{{ m }}</span>
        }
        @if (multiple()) {
          <span class="system">{{ systemName(e.paymentSystem) }}</span>
        }
        @if (denial()) {
          <app-status kind="critical">Denied</app-status>
        }
      </h3>
      @if (description()) {
        <p class="description">{{ description() }}</p>
      }
      @if (denial()) {
        <!-- With its fee schedule amount below, a denied line would read as one Medicare pays. -->
        <p class="denial">
          <app-status kind="critical" class="reason"
            >Medicare pays
            {{
              e.payee ? 'the ' + (e.payee === 'facility' ? 'hospital' : e.payee) + ' ' : ''
            }}nothing for this line. {{ denial() }}</app-status
          >
        </p>
      }
      @if (l.coverage; as c) {
        <!-- Just above the amounts, so a not-covered code is seen with them (CODE-06, DSN-06). -->
        <app-coverage [coverage]="c" [sourced]="false" />
      }
      <dl class="amounts">
        @for (kind of kinds; track kind) {
          @if (e.amounts[kind]; as amount) {
            <!-- With one line, an amount in the totals is said there once; the result names its edits once too. -->
            @if (!(summarized() || lacks()) || !inTotals(kind)) {
              <!-- With no amount at all, why is said above. -->
              @if (!lacks() || amount.status !== 'unavailable') {
                <dt>
                  @if (glossary.find(amountName(kind))) {
                    <app-term [term]="amountName(kind)">{{ amountName(kind) }}</app-term>
                  } @else {
                    {{ amountName(kind) }}
                  }
                </dt>
                <dd>
                  @switch (amount.status) {
                    @case ('available') {
                      <span class="amount">{{ dollars(amount.value ?? '') }}</span>
                    }
                    @case ('scenarios') {
                      @for (s of amount.scenarios ?? []; track s.deductible) {
                        <span class="scenario">
                          {{ scenarioName(s.deductible) }}
                          <span class="amount">{{ dollars(s.value) }}</span>
                        </span>
                      }
                    }
                    @default {
                      @if (openSpan(e, kind); as span) {
                        <span class="amount">{{ spanText(span) }}</span>
                      } @else {
                        <app-status kind="muted">Unavailable</app-status>
                      }
                      {{ amount.reason?.text }}
                    }
                  }
                  @if (kind === 'feeSchedule' && rate()) {
                    <span class="badge">{{ rate() }}</span>
                  }
                  @if (kind === 'allowed' && cuts().length > 0) {
                    <span class="hint">{{ cuts().join('. ') }}</span>
                  }
                  @for (edit of amount.beforeEdits; track edit) {
                    <app-status kind="caution">Before edits: {{ edit }}</app-status>
                  }
                </dd>
              }
            }
          }
        }
      </dl>
      @if (free()) {
        <p>
          <app-status kind="info">{{ free() }}</app-status>
        </p>
      }
      @for (reference of e.references; track $index) {
        @let label = referenceLabel(reference.label.text);
        <div class="reference">
          @if (label.note) {
            <p>
              <app-status kind="info">{{ label.note }}</app-status>
            </p>
          }
          <p>
            {{ label.text }}
            @if (reference.amount) {
              <span class="amount">{{ dollars(reference.amount) }}</span>
            }
          </p>
          @if (reference.source) {
            <p class="badge">{{ sourceText(reference.source) }}</p>
          }
        </div>
      }
      @for (bonus of e.bonuses; track bonus.rule) {
        <div class="reference">
          <p>
            {{ bonus.label.text }}
            @if (bonus.amount.status === 'available' && bonus.amount.value) {
              <span class="amount">{{ dollars(bonus.amount.value) }}</span>
            }
            @for (scenario of bonus.amount.scenarios ?? []; track scenario.deductible) {
              <span class="amount"
                >{{ scenarioName(scenario.deductible) }}: {{ dollars(scenario.value) }}</span
              >
            }
          </p>
        </div>
      }
      @if (e.facts.chargeReview.status !== 'notCompared') {
        <p class="charge">Charge review: {{ e.facts.chargeReview.reason.text }}</p>
      }
      @if (l.codeSource; as cs) {
        <!-- Where the code and its coverage came from, for whoever checks: once, folded (EXP-09). -->
        <details class="badge">
          <summary>Where the code and coverage come from</summary>
          <p>Code: {{ sourceText(cs) }}</p>
          @if (l.coverage?.source; as source) {
            <p>Coverage indicator: {{ sourceText(source) }}</p>
          }
        </details>
      }
      <div class="actions">
        @if (e.trace?.length) {
          <button
            type="button"
            [attr.aria-expanded]="open()"
            [attr.aria-controls]="key() + '-math'"
            (click)="open.set(!open())"
          >
            {{ open() ? 'Hide the math' : 'Show the math' }}
          </button>
        }
        <button type="button" (click)="copy()">Copy calculation</button>
        <span class="copied" role="status">{{ copied() }}</span>
      </div>
      <div [id]="key() + '-math'" [hidden]="!open()">
        @if (open() && e.trace) {
          <app-math
            [trace]="e.trace"
            [key]="key()"
            [label]="'line ' + l.id"
            [line]="l.id"
            [of]="of()"
          />
        }
      </div>
    </article>
  `,
})
export class LineResult {
  readonly line = input.required<Schemas['LineBodyResult']>();
  readonly estimate = input.required<Schemas['EstimateBody']>();
  /** Unique on the page. */
  readonly key = input.required<string>();
  readonly note = input.required<string>();
  readonly description = input<string | null>(null);
  /** The only line of its group: its allowed, Medicare and patient amounts are the totals above, not repeated. */
  readonly summarized = input(false);

  /** That neither the deductible nor coinsurance applies, where it holds for this line and not its whole group. */
  readonly free = input('');

  /** No line of its group has an amount, and why is said once above. */
  readonly lacks = input(false);

  protected readonly glossary = inject(GlossaryService);
  protected readonly kinds = amountKinds;
  protected inTotals(kind: string): boolean {
    return (totalKinds as readonly string[]).includes(kind);
  }
  protected readonly amountName = amountName;
  protected readonly dollars = dollars;
  protected readonly referenceLabel = referenceLabel;
  protected readonly scenarioName = scenarioName;
  protected readonly openSpan = openSpan;
  protected readonly spanText = spanText;
  protected readonly sourceText = sourceText;
  protected readonly systemName = systemName;
  protected readonly open = signal(false);
  protected readonly copied = signal('');
  protected readonly multiple = computed(() => this.line().estimates.length > 1);
  /** Why the line is allowed less than its fee schedule amount: the rules between the two in its math (EXP-01). */
  protected readonly cuts = computed(() =>
    cutBy(this.estimate()).map((rule) => this.rules.name(rule)),
  );
  /** Why Medicare denies the line, as the worksheet says beside it (ENG-10). */
  protected readonly denial = computed(() => denialOf(this.estimate()));
  protected readonly rate = computed(() => rateText(this.estimate().facts.rateSource));

  protected readonly of = computed(() => estimateOf(this.estimate()));
  private readonly steps = inject(StepLinks);

  constructor() {
    // A number of another estimate came from a step here: the math opens, and shows the step itself.
    effect(() => {
      const asked = this.steps.asked();
      if (asked && asked.line === this.line().id && asked.of === this.of()) {
        this.open.set(true);
      }
    });
  }

  private readonly rules = inject(RuleNames);
  private readonly sources = inject(Sources);

  /** Copies the math, labels and citations as plain text; nothing is stored (EXP-05). */
  protected async copy(): Promise<void> {
    const ids = (this.estimate().trace ?? []).flatMap((s) =>
      [...s.inputs, ...s.facts].flatMap((v) =>
        v.source.kind === 'file' && v.source.sourceId ? [v.source.sourceId] : [],
      ),
    );
    const text = calculation(
      this.line(),
      this.estimate(),
      this.note(),
      (id) => this.rules.name(id),
      await this.sources.all(ids),
    );
    try {
      await navigator.clipboard.writeText(text);
      this.copied.set('Calculation copied.');
    } catch {
      this.copied.set('The calculation could not be copied. Allow clipboard access and try again.');
    }
  }
}
