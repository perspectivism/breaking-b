import { NgTemplateOutlet } from '@angular/common';
import {
  Component,
  DOCUMENT,
  DestroyRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { DescriptionPreference } from '../core/descriptions';
import { Status } from '../shared/status';
import { WorksheetStore } from '../worksheet/worksheet-store';
import { BreakdownBar } from './breakdown-bar';
import { Coverage } from './coverage';
import { LineResult } from './line-result';
import {
  affectsText,
  amountName,
  amountText,
  attention,
  bars,
  dataText,
  dollars,
  facts,
  fillsText,
  groups,
  lineNames,
  linesOf,
  qpStatusName,
  scenarioName,
  settingName,
  systemName,
  totalKinds,
} from './view';

const inputNames: Readonly<Partial<Record<string, string>>> = {
  cbsa: "the facility's core-based statistical area (CBSA)",
  ccn: "the hospital's CMS Certification Number (CCN)",
  charge: 'the charge',
  dateOfService: 'the date of service',
  location: 'a ZIP code',
  mipsPercent: 'the Merit-based Incentive Payment System adjustment',
  modifiers: 'the modifiers',
  participation: 'the Medicare participation',
  patients: 'the number of patients',
  providerType: 'the practitioner',
  qpStatus: 'whether the clinician is a qualifying Alternative Payment Model participant',
  rentalMonth: 'the rental month',
  session: 'the session',
  units: 'the units',
  zip: 'a ZIP code',
};

/**
 * One set of estimates, in the order every result reads (RES-06): per payment system, the totals with their
 * summaries (ENG-09), the facts beside them and the attention list; then each line.
 */
@Component({
  selector: 'app-estimate-set',
  imports: [BreakdownBar, Coverage, LineResult, NgTemplateOutlet, Status],
  styleUrl: './estimate-set.scss',
  template: `
    <!-- Payment systems side by side: columns on a wide screen, an accordion on a phone (RESP-02). -->
    <div class="systems" [class.several]="groups().length > 1">
      @for (group of groups(); track group.key) {
        @if (accordion()) {
          <details class="group" [open]="$first">
            <summary>
              <ng-container
                [ngTemplateOutlet]="heading"
                [ngTemplateOutletContext]="{ $implicit: group }"
              />
            </summary>
            <ng-container
              [ngTemplateOutlet]="body"
              [ngTemplateOutletContext]="{ $implicit: group }"
            />
          </details>
        } @else {
          <section class="group" [attr.aria-labelledby]="prefix() + group.key + '-heading'">
            <ng-container
              [ngTemplateOutlet]="heading"
              [ngTemplateOutletContext]="{ $implicit: group }"
            />
            <ng-container
              [ngTemplateOutlet]="body"
              [ngTemplateOutletContext]="{ $implicit: group }"
            />
          </section>
        }
      }
    </div>
    <ng-template #heading let-group>
      <h3 [id]="prefix() + group.key + '-heading'">
        {{ systemName(group.system) }}
        @if (group.setting) {
          <span class="setting">{{ settingName(group.setting) }}</span>
        }
        @if (group.qpStatus) {
          <span class="setting">{{ qpStatusName(group.qpStatus) }}</span>
        }
      </h3>
    </ng-template>
    <ng-template #body let-group>
      @let f = facts(group);
      @let items = attention(group);
      <div class="first">
        <div class="summary">
          <dl class="totals">
            @for (kind of totalKinds; track kind) {
              @if (group.totals.get(kind); as total) {
                <div class="total">
                  <dt>{{ amountName(kind) }}</dt>
                  <dd>
                    @switch (total.value.status) {
                      @case ('available') {
                        <span class="amount">{{ amountText(total.value) }}</span>
                      }
                      @case ('scenarios') {
                        @for (s of total.value.scenarios ?? []; track s.deductible) {
                          <span class="scenario">
                            {{ scenarioName(s.deductible) }}
                            <span class="amount">{{ dollars(s.value) }}</span>
                          </span>
                        }
                      }
                      @default {
                        <app-status kind="muted">Unavailable</app-status>
                        <span>{{ total.value.reason?.text }}</span>
                      }
                    }
                    <span class="count">
                      {{ linesOf(total.linesIncluded.length, total.linesTotal) }}
                    </span>
                    @for (sub of total.subtotals; track $index) {
                      <span class="subtotal">
                        Subtotal, {{ lineNames(sub.linesIncluded) }}: {{ amountText(sub.value) }}
                      </span>
                    }
                    @for (x of total.excluded; track x.line) {
                      <span class="excluded">Line {{ x.line }} not included: {{ x.text }}</span>
                    }
                    @for (label of total.labels; track label.reason) {
                      <app-status kind="info">{{ label.text }}</app-status>
                    }
                  </dd>
                </div>
              }
            }
          </dl>
          @for (bar of bars(group); track bar.name) {
            <app-breakdown-bar [bar]="bar" />
          }
          <ul class="facts" aria-label="Facts">
            <li>Date of service {{ f.dates.join(', ') }}. {{ f.dateBases.join(' ') }}</li>
            <li>{{ f.geography.join(', ') }}</li>
            @for (d of f.defaults; track d.reason) {
              <li>{{ d.text }}</li>
            }
          </ul>
        </div>
        @if (items.length > 0) {
          <aside class="attention" [attr.aria-labelledby]="prefix() + group.key + '-attention'">
            <h4 [id]="prefix() + group.key + '-attention'">
              <app-status kind="caution">Attention ({{ items.length }})</app-status>
            </h4>
            <ul>
              @for (item of items; track item.reason + item.text) {
                <li>
                  <p>
                    <strong>{{ lineNames(item.lines) }}:</strong> {{ item.text }}
                    {{ affectsText(item.affects) }}
                  </p>
                  @for (
                    step of usable(item.nextSteps);
                    track step.action + (step.parameter ?? '')
                  ) {
                    <button type="button" (click)="act(step, item.lines[0])">
                      {{ stepName(step) }}
                    </button>
                  }
                </li>
              }
            </ul>
          </aside>
        }
      </div>
      <div class="lines">
        @for (entry of group.entries; track entry.line.id + entry.estimate.paymentSystem) {
          @if (changed(entry.line.id)) {
            <p>
              <app-status kind="info"
                >Line {{ entry.line.id }}: amount changed after repricing</app-status
              >
            </p>
          }
          <app-line-result
            [line]="entry.line"
            [estimate]="entry.estimate"
            [key]="prefix() + 'line-' + entry.line.id + '-' + group.key"
            [note]="note()"
            [description]="description(entry.line.input.code)"
          />
        }
      </div>
    </ng-template>
    @for (line of unpriced(); track line.id) {
      <section class="group" [attr.aria-labelledby]="prefix() + 'unpriced-' + line.id">
        <h3 [id]="prefix() + 'unpriced-' + line.id">
          Line {{ line.id }} <span class="code">{{ line.input.code }}</span>
        </h3>
        <p>
          <app-status kind="muted">Estimate unavailable</app-status> {{ line.unavailable?.text }}
        </p>
        @if (line.coverage; as c) {
          <app-coverage [coverage]="c" />
        }
        @if (line.availablePricingDates.length > 0) {
          <p class="hint">Available pricing dates: {{ ranges(line.availablePricingDates) }}</p>
        }
        @if (dataText(line.data?.outcome); as text) {
          <p>{{ text }}</p>
        }
        @for (item of line.attention; track item.reason + item.text) {
          @if (item.text !== line.unavailable?.text) {
            <p>{{ item.text }}</p>
          }
          @for (step of usable(item.nextSteps); track step.action + (step.parameter ?? '')) {
            <button type="button" (click)="act(step, line.id)">{{ stepName(step) }}</button>
          }
        }
      </section>
    }
  `,
})
export class EstimateSet {
  readonly lines = input.required<readonly Schemas['LineBodyResult'][]>();
  readonly totals = input.required<readonly Schemas['TotalBody'][]>();
  readonly note = input.required<string>();
  /** Prefixes IDs, so two sets can share the page. */
  readonly prefix = input.required<string>();

  protected readonly totalKinds = totalKinds;
  protected readonly amountName = amountName;
  protected readonly amountText = amountText;
  protected readonly affectsText = affectsText;
  protected readonly attention = attention;
  protected readonly bars = bars;
  protected readonly facts = facts;
  protected readonly lineNames = lineNames;
  protected readonly linesOf = linesOf;
  protected readonly dollars = dollars;
  protected readonly scenarioName = scenarioName;
  protected readonly systemName = systemName;
  protected readonly settingName = settingName;
  protected readonly qpStatusName = qpStatusName;
  protected readonly groups = computed(() => groups(this.lines(), this.totals()));
  protected readonly unpriced = computed(() =>
    this.lines().filter((l) => l.estimates.length === 0),
  );

  private readonly store = inject(WorksheetStore);
  private readonly account = inject(AccountService);
  private readonly preference = inject(DescriptionPreference);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly narrow = signal(false);

  /** Several payment systems on a narrow screen take turns, never compressed columns (RESP-02). */
  protected readonly accordion = computed(() => this.narrow() && this.groups().length > 1);

  constructor() {
    const query = this.document.defaultView?.matchMedia('(width < 60rem)');
    if (query) {
      this.narrow.set(query.matches);
      const changed = (e: MediaQueryListEvent): void => {
        this.narrow.set(e.matches);
      };
      query.addEventListener('change', changed);
      inject(DestroyRef).onDestroy(() => {
        query.removeEventListener('change', changed);
      });
    }
  }

  protected changed(id: string): boolean {
    const key = this.store.keyOf(id);
    return !!key && this.store.changedAmounts().has(key);
  }

  protected description(code: string | undefined): string | null {
    const item = code ? this.store.found().get(code) : undefined;
    return item ? this.preference.primary(item) : null;
  }

  protected ranges(ranges: readonly Schemas['DateRangeBody'][]): string {
    return ranges.map((r) => (r.from === r.to ? r.from : `${r.from} to ${r.to}`)).join(', ');
  }

  /** The next steps this page can take now; the reference-date offer is shown once, above the results. */
  protected readonly dataText = dataText;

  protected usable(steps: readonly Schemas['NextStepBody'][]): Schemas['NextStepBody'][] {
    return steps.filter(
      (s) =>
        s.action === 'load' ||
        s.action === 'enterInput' ||
        s.action === 'otherDate' ||
        s.action === 'suppliedRate' ||
        (s.action === 'webLookup' && this.account.webLookupOn()),
    );
  }

  protected stepName(step: Schemas['NextStepBody']): string {
    return step.action === 'load'
      ? 'Load data and reprice'
      : step.action === 'otherDate'
        ? 'Choose another date'
        : step.action === 'suppliedRate'
          ? 'Use your own rate'
          : step.action === 'webLookup'
            ? `Look up the ${fillsText(step.fills)} on the web · Paid lookup`
            : `Enter ${(step.parameter && inputNames[step.parameter]) || 'the missing input'}`;
  }

  /** Moves focus to the worksheet field the step fills. */
  protected act(step: Schemas['NextStepBody'], lineId: string | undefined): void {
    if (step.action === 'load') {
      void this.store.loadAndReprice(step);
      return;
    }
    if (step.action === 'webLookup' && lineId) {
      this.store.openLookup([{ line: lineId, fields: [...step.fills] }]);
      return;
    }
    const key = lineId ? this.store.keyOf(lineId) : null;
    if (step.action === 'suppliedRate' && key) {
      // The field appears on the next render (ENG-13).
      this.store.offerRate(key, step.value ?? '');
      afterNextRender(
        () => {
          const field = this.document.getElementById(`suppliedRate-${key}`);
          field?.focus();
          field?.scrollIntoView({ block: 'center' });
        },
        { injector: this.injector },
      );
      return;
    }
    const field = step.action === 'otherDate' ? 'dateOfService' : (step.parameter ?? '');
    const id =
      field === 'location' || field === 'zip' || !key ? 'worksheet-zip' : `${field}-${key}`;
    const target =
      this.document.getElementById(id) ??
      (key ? this.document.getElementById(`code-${key}`) : null);
    target?.focus();
    target?.scrollIntoView({ block: 'center' });
  }
}
