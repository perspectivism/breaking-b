import { NgTemplateOutlet } from '@angular/common';
import { bringIntoView } from '../shared/bring-into-view';
import {
  Component,
  DOCUMENT,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
} from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { DescriptionPreference } from '../core/descriptions';
import { narrowWindow } from '../shared/narrow-window';
import { Status } from '../shared/status';
import { Term } from '../shared/term';
import { GlossaryService } from '../core/glossary';
import { WorksheetStore } from '../worksheet/worksheet-store';
import { BreakdownBar } from './breakdown-bar';
import { ClaimLines } from './claim-lines';
import { ClaimTotals } from './claim-totals';
import { Coverage } from './coverage';
import { LineResult } from './line-result';
import { RuleNames } from './sources';
import {
  affectsText,
  amountName,
  amountText,
  attention,
  type Attention,
  addition,
  adjusted,
  bars,
  type Claim,
  claims,
  dataText,
  decides,
  dollars,
  openSpan,
  deductibleFirst,
  enteredDeductibles,
  facts,
  fillsText,
  groups,
  type Group,
  type Lacking,
  lacking,
  lineNames,
  linesOf,
  listing,
  ownLabels,
  hospitalPaidText,
  partial,
  rateName,
  reduces,
  unassigned,
  sharedLabels,
  spanText,
  freeGroup,
  noDeductible,
  freeText,
  scenarioName,
  paidAtCost,
  shownValue,
  systemName,
  totalKinds,
  unknownDeductibleYear,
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
  setting: 'the place of service',
  units: 'the units',
  zip: 'a ZIP code',
};

/**
 * One set of estimates, in the order every result reads (RES-06): per payment system, the totals with their
 * summaries (ENG-09), the facts beside them and the attention list; then each line.
 */
@Component({
  selector: 'app-estimate-set',
  imports: [
    BreakdownBar,
    ClaimLines,
    ClaimTotals,
    Coverage,
    LineResult,
    NgTemplateOutlet,
    Status,
    Term,
  ],
  styleUrl: './estimate-set.scss',
  template: `
    <!-- The claim's total first, since the page comes to rest here after Price claim (WS-07, WS-09). -->
    <app-claim-totals
      [claims]="claims()"
      [prefix]="prefix()"
      [said]="pricedOnlySaid()"
      [asks]="open().place || open().status"
      [keeps]="questions()"
    />
    <!-- Lines with no estimate, once for the whole estimate, each with the way to its reason below (ENG-09). -->
    @if (unpriced().length > 0 && groups().length > 0) {
      <p class="left-out">
        @for (label of leftOut(); track label) {
          <app-status kind="caution">{{ label }}</app-status>
        } @empty {
          @if (totaled()) {
            {{ leftOutText() }}
          }
        }
        @for (line of unpriced(); track line.id) {
          <button type="button" class="link" (click)="showUnpriced(line.id)">
            Why line {{ line.id }} has no estimate
          </button>
        }
      </p>
    }
    <!-- Several amounts for want of a fact the claim does not say: asked once, above them, rather than left to the
      reader to compare (RES-06). -->
    @if (questions()) {
      <section class="which" [attr.aria-labelledby]="prefix() + 'which'">
        <h3 [id]="prefix() + 'which'">Which one applies?</h3>
        <!-- What an answer does is said with its question: the panel's own words can be out of view. -->
        <div role="status" class="pricing screen-only">
          @if (store.pricingAnswer()) {
            <span class="delayed hint">Pricing…</span>
          }
        </div>
        <!-- The same words before and after an answer, so nothing below them moves. -->
        <p>
          What Medicare pays depends on this. Choose an answer to see only the amount that applies.
        </p>
        @if (asked().place) {
          <div role="group" [attr.aria-labelledby]="prefix() + 'which-place'">
            <p [id]="prefix() + 'which-place'">Where was the service given?</p>
            <button
              type="button"
              [attr.aria-pressed]="store.worksheet().setting === 'nonFacility'"
              [attr.aria-disabled]="store.holdsAnswers()"
              (click)="store.decide('setting', 'nonFacility')"
            >
              Office or home (11, 12)
            </button>
            <button
              type="button"
              [attr.aria-pressed]="store.worksheet().setting === 'facility'"
              [attr.aria-disabled]="store.holdsAnswers()"
              (click)="store.decide('setting', 'facility')"
            >
              Facility, such as a hospital
            </button>
            <button
              type="button"
              [attr.aria-pressed]="store.worksheet().setting === ''"
              [attr.aria-disabled]="store.holdsAnswers()"
              (click)="store.decide('setting', '')"
            >
              Not sure: show both
            </button>
          </div>
        }
        @if (asked().status) {
          <div role="group" [attr.aria-labelledby]="prefix() + 'which-status'">
            <p [id]="prefix() + 'which-status'">
              Is the clinician a qualifying participant (QP) in an Advanced Alternative Payment
              Model (APM) this year?
            </p>
            <button
              type="button"
              [attr.aria-pressed]="store.worksheet().qpStatus === 'notQp'"
              [attr.aria-disabled]="store.holdsAnswers()"
              (click)="store.decide('qpStatus', 'notQp')"
            >
              No
            </button>
            <button
              type="button"
              [attr.aria-pressed]="store.worksheet().qpStatus === 'qp'"
              [attr.aria-disabled]="store.holdsAnswers()"
              (click)="store.decide('qpStatus', 'qp')"
            >
              Yes
            </button>
            <button
              type="button"
              [attr.aria-pressed]="store.worksheet().qpStatus === ''"
              [attr.aria-disabled]="store.holdsAnswers()"
              (click)="store.decide('qpStatus', '')"
            >
              Not sure: show both
            </button>
          </div>
        }
        <div role="alert" class="failed screen-only">
          @if (store.answerFailure(); as text) {
            <p>
              <app-status kind="critical">{{ text }}</app-status>
            </p>
          }
        </div>
      </section>
    }
    <!-- One claim line by line, before the same amounts by fee schedule. -->
    @if (listed() && !apart()) {
      <app-claim-lines
        [claim]="claims()[0]"
        [lines]="lines()"
        [prefix]="prefix()"
        [keeps]="questions()"
      />
    }
    <!-- What the parts below are, and how to open the folded ones. -->
    @if (breakdown(); as title) {
      <ng-container
        [ngTemplateOutlet]="parts"
        [ngTemplateOutletContext]="{ $implicit: title, of: systems().length }"
      />
    }
    <ng-template #parts let-title let-of="of">
      <div class="breakdown">
        <h3>{{ title }}</h3>
        <!-- With the question on the page, its room stays when an answer leaves nothing to open. -->
        @if (accordion() || questions()) {
          <p class="hint screen-only" [class.room]="!accordion()">
            Select {{ of > 1 ? 'a fee schedule' : 'an amount' }} to open or close it.
          </p>
        }
      </div>
    </ng-template>
    <!-- Payment systems side by side: columns on a wide screen, an accordion on a phone (RESP-02). Where a facility and a
      clinician are each paid, under the claim they are on (PS-04). -->
    <div [class.columns]="beside()">
      @for (claim of claims(); track claim.key) {
        <div class="on-claim" [class.level]="beside()">
          @if (apart()) {
            <app-claim-lines
              [claim]="claim"
              [lines]="lines()"
              [prefix]="prefix()"
              [keeps]="questions()"
            />
            @if (claim.groups.length > 1) {
              <ng-container
                [ngTemplateOutlet]="parts"
                [ngTemplateOutletContext]="{ $implicit: 'Breakdown by fee schedule', of: 2 }"
              />
            }
          }
          <div class="systems" [class.several]="claim.groups.length > 1 && !folds(claim)">
            @for (group of claim.groups; track group.slot) {
              @if (folds(claim)) {
                <details class="group" [open]="$first">
                  <summary>
                    <ng-container
                      [ngTemplateOutlet]="heading"
                      [ngTemplateOutletContext]="{ $implicit: group }"
                    />
                    @if (allowed(group); as amount) {
                      <span class="amount">{{ amount }}</span>
                    }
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
        </div>
      }
    </div>
    <!-- The modifier a line lacks, added and priced in one press (RES-04). -->
    <ng-template #fix let-id>
      @let key = store.keyOf(id);
      @let fixes = store.modifierFixes(key);
      @if (key && fixes.length > 0) {
        <div class="actions">
          @for (m of fixes; track m.join(' ')) {
            <button
              type="button"
              class="primary"
              [attr.aria-disabled]="store.inFlight()"
              (click)="store.addModifiers(key, m)"
            >
              Add {{ m.join(' ') }} to line {{ id }} and reprice
            </button>
          }
        </div>
      }
    </ng-template>
    <ng-template #heading let-group>
      <h3 [id]="prefix() + group.key + '-heading'">
        {{ systemName(group.system) }}
        @if (rateName(group.setting, group.qpStatus); as rate) {
          <span class="setting">{{ rate }}</span>
        }
        <!-- Such as a hospital's therapy, which this fee schedule pays the hospital for (PS-04). -->
        @if (hospitalPaidText(group)) {
          <span class="setting">Paid to the hospital</span>
        }
      </h3>
    </ng-template>
    <ng-template #body let-group>
      @let f = facts(group);
      @let without = lacking(group);
      @let items = without.length > 0 ? besides(group, without) : attention(group);
      @let drawn = bars(group);
      @if (hospitalPaidText(group); as text) {
        <p class="paid-to">{{ text }}</p>
      }
      <div class="first">
        <div class="summary">
          <!-- Where no line takes the deductible, how much of it is paid changes nothing. -->
          @let entered =
            noDeductible(group)
              ? []
              : enteredDeductibles(f.dates, deductibles(), deductibleFirst(group));
          @if (without.length === 0 && (f.deductible || entered.length > 0)) {
            <!-- Before the amounts it splits in two, so each "If ..." label is explained where it is read; an entered
              deductible is said there too, so the amounts it reduces are explained (ADJ-07). -->
            <div class="deductible" role="note">
              @for (text of entered; track text) {
                <p>{{ text }}</p>
              }
              @if (f.deductible; as d) {
                <p>{{ d.text }}</p>
                <button type="button" (click)="enterDeductible(f.dates)">
                  Enter the deductible
                </button>
              }
            </div>
          }
          <!-- With no amount at all, why, once, and the way to one, in place of three amounts that each say so (RES-04). -->
          @for (l of without; track l.line) {
            <div class="lacks">
              <p>
                @if (without.length > 1) {
                  <strong>Line {{ l.line }}</strong>
                }
                <app-status [kind]="l.why.mark ?? 'muted'">{{ l.why.text }}</app-status>
              </p>
              @for (text of unpressed(l); track text) {
                <p>{{ text }}</p>
              }
              @if (asksModifier(l.nextSteps)) {
                <ng-container
                  [ngTemplateOutlet]="fix"
                  [ngTemplateOutletContext]="{ $implicit: l.line }"
                />
              }
              @if (usable(l.nextSteps).length > 0) {
                <div class="actions">
                  @for (step of usable(l.nextSteps); track step.action + (step.parameter ?? '')) {
                    <button type="button" (click)="act(step, l.line)">
                      {{ stepName(step, l.line) }}
                    </button>
                  }
                </div>
              }
            </div>
          }
          @if (without.length === 0) {
            <dl class="totals">
              <!-- With the breakdown drawn, the Medicare and patient amounts are its text: shown there, once (DSN-08). -->
              @for (kind of drawn.length > 0 ? ['allowed'] : totalKinds; track kind) {
                @if (group.totals.get(kind); as total) {
                  <div class="total">
                    <dt>
                      @if (glossary.find(amountName(kind))) {
                        <app-term [term]="amountName(kind)">{{ amountName(kind) }}</app-term>
                      } @else {
                        {{ amountName(kind) }}
                      }
                    </dt>
                    <dd>
                      <!-- A line that cannot be priced leaves the others' sum as the amount, marked Subtotal; the lines
                      left out are said once (ENG-09, RES-06). -->
                      @let isPartial = partial(total);
                      @let shown = shownValue(total);
                      @switch (shown.status) {
                        @case ('available') {
                          <span class="amount" [style.--chars]="amountText(shown).length">{{
                            amountText(shown)
                          }}</span>
                        }
                        @case ('scenarios') {
                          @for (s of shown.scenarios ?? []; track s.deductible) {
                            <span class="scenario">
                              {{ scenarioName(s.deductible) }}
                              <span class="amount">{{ dollars(s.value) }}</span>
                            </span>
                          }
                        }
                        @default {
                          @if (openSpan(group, kind); as span) {
                            <span class="amount" [style.--chars]="spanText(span).length">{{
                              spanText(span)
                            }}</span>
                          } @else {
                            <app-status kind="muted">Unavailable</app-status>
                          }
                          <span>{{ shown.reason?.text }}</span>
                        }
                      }
                      <span class="count">
                        @if (isPartial) {
                          <app-status kind="caution">Subtotal</app-status>
                        }
                        {{ linesOf(total.linesIncluded.length, total.linesTotal) }}
                      </span>
                      @if (!isPartial) {
                        @for (sub of total.subtotals; track $index) {
                          <span class="subtotal">
                            Subtotal, {{ lineNames(sub.linesIncluded) }}:
                            {{ amountText(sub.value) }}
                          </span>
                        }
                      }
                      @for (label of unsaid(ownLabels(group, [kind])); track label.reason) {
                        <app-status kind="info">{{ label.text }}</app-status>
                      }
                    </dd>
                  </div>
                }
              }
            </dl>
          }
          <!-- A priced line left out of some amounts; a line with no estimate at all is said once, above. -->
          @let out = left(group, drawn.length > 0 ? ['allowed'] : totalKinds);
          @if (out.length > 0 && without.length === 0) {
            <ul class="excluded" aria-label="Lines not included">
              @for (text of out; track text) {
                <li>{{ text }}</li>
              }
            </ul>
          }
          @for (label of unsaid(sharedLabels(group)); track label.reason) {
            <p>
              <app-status kind="info">{{ label.text }}</app-status>
            </p>
          }
          @let nothing = freeGroup(group);
          @if (nothing) {
            <p>
              <app-status kind="info">{{ nothing }}</app-status>
            </p>
          }
          @if (drawn.length > 0) {
            <section class="who-pays" [attr.aria-labelledby]="prefix() + group.key + '-who-pays'">
              <h4 [id]="prefix() + group.key + '-who-pays'">Who pays the allowed amount</h4>
              @for (bar of drawn; track bar.name) {
                <app-breakdown-bar [bar]="bar" />
              }
              @for (label of unsaid(ownLabels(group, split)); track label.reason) {
                <p>
                  <app-status kind="info">{{ label.text }}</app-status>
                </p>
              }
              @if (reduces(drawn)) {
                <p class="hint">
                  Federal cut: the across-the-board cut (sequestration) to what Medicare pays.
                  {{
                    unassigned(group)
                      ? 'On a line that is not assigned, Medicare pays the patient that much less, so the patient bears it; on any other line, the provider receives that much less.'
                      : 'The patient does not pay it; the provider receives that much less.'
                  }}
                </p>
              }
            </section>
          }
          @for (text of [addition(group), adjusted(group)]; track $index) {
            @if (text) {
              <p class="hint">{{ text }}</p>
            }
          }
          <!-- What place the amounts are for stays in view: a national amount is not the local one (WS-01). -->
          @if (without.length === 0) {
            <p class="hint">{{ f.geography.join('. ') }}.</p>
          }
          <details class="assumed">
            <summary>What this estimate assumes</summary>
            <ul class="facts" aria-label="Facts">
              <li>Date of service {{ f.dates.join(', ') }}. {{ f.dateBases.join(' ') }}</li>
              @for (d of f.defaults; track d.reason) {
                <!-- "For priced lines only" is said once, above, where a line has no estimate. -->
                @if (!pricedOnlySaid() || d.reason !== 'priced_lines_only') {
                  <li>{{ d.lines.length > 0 ? lineNames(d.lines) + ': ' : '' }}{{ d.text }}</li>
                }
              }
            </ul>
          </details>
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
                    <strong>{{ itemHeading(item) }}:</strong>
                    {{ item.text }}
                    {{ affectsText(item.affects) }}
                  </p>
                  @if (asksModifier(item.nextSteps)) {
                    <ng-container
                      [ngTemplateOutlet]="fix"
                      [ngTemplateOutletContext]="{ $implicit: item.lines[0] }"
                    />
                  }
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
            <p class="screen-only">
              <app-status kind="info"
                >Line {{ entry.line.id }}: amount changed after repricing</app-status
              >
            </p>
          }
          <app-line-result
            [lacks]="without.length > 0"
            [line]="entry.line"
            [estimate]="entry.estimate"
            [key]="prefix() + 'line-' + entry.line.id + '-' + group.key"
            [note]="note()"
            [description]="description(entry.line.input)"
            [summarized]="group.entries.length === 1"
            [free]="nothing ? '' : freeText(entry.estimate)"
          />
        }
      </div>
    </ng-template>
    @for (line of unpriced(); track line.id) {
      <section class="group" [attr.aria-labelledby]="prefix() + 'unpriced-' + line.id">
        <h3 [id]="prefix() + 'unpriced-' + line.id" tabindex="-1">
          Line {{ line.id }} <span class="code">{{ line.input.code }}</span>
        </h3>
        <p>
          <app-status kind="muted">{{
            paidAtCost(line) ? 'Paid at cost' : 'Estimate unavailable'
          }}</app-status>
          {{ line.unavailable?.text }}
        </p>
        <!-- Said by the offer too, but the way here from the total passes it by (ENG-12). -->
        @if (groups().length > 0) {
          @for (r of noEarlier(); track r.line) {
            @if (r.line === line.id && r.text !== line.unavailable?.text) {
              <p>{{ r.text }}</p>
            }
          }
        }
        <!-- A typed rate the reply refused is said here too, where the person is looking (ENG-13). -->
        @for (r of refused(); track r.line) {
          @if (r.line === line.id) {
            <p><app-status kind="caution">Your rate</app-status> {{ r.text }}</p>
          }
        }
        <ng-container [ngTemplateOutlet]="fix" [ngTemplateOutletContext]="{ $implicit: line.id }" />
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
          @if (usable(item.nextSteps).length > 0) {
            <div class="actions">
              @for (step of usable(item.nextSteps); track step.action + (step.parameter ?? '')) {
                <button type="button" (click)="act(step, line.id)">
                  {{ stepName(step, line.id) }}
                </button>
              }
            </div>
          }
        }
        @if (line.coverage; as c) {
          @if (c.source || c.notCovered) {
            <app-coverage [coverage]="c" />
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
  /** The set's "For priced lines only" labels, one a year, said here instead of above when a line has no estimate. */
  readonly leftOut = input<readonly string[]>([]);
  /** Whether "For priced lines only" is said once for the set, so its totals and lines do not repeat it (ENG-09). */
  readonly pricedOnlySaid = input(false);
  /** Typed rates the reply refused, said under each unavailable line they were for (ENG-13). */
  readonly refused = input<readonly Schemas['LineReason'][]>([]);
  /** Why a line gets no estimate with earlier rates either, said under it (ENG-12). */
  readonly noEarlier = input<readonly Schemas['LineReason'][]>([]);

  protected readonly totalKinds = totalKinds;
  protected readonly amountName = amountName;
  protected readonly amountText = amountText;
  protected readonly affectsText = affectsText;
  protected readonly attention = attention;
  protected readonly lacking = lacking;
  protected readonly addition = addition;
  protected readonly adjusted = adjusted;
  protected readonly bars = bars;
  protected readonly facts = facts;
  protected readonly deductibleFirst = deductibleFirst;
  protected readonly enteredDeductibles = enteredDeductibles;
  protected readonly lineNames = lineNames;
  protected readonly linesOf = linesOf;
  protected readonly dollars = dollars;
  protected readonly scenarioName = scenarioName;
  protected readonly systemName = systemName;
  protected readonly rateName = rateName;
  protected readonly reduces = reduces;
  protected readonly unassigned = unassigned;
  protected readonly ownLabels = ownLabels;
  protected readonly sharedLabels = sharedLabels;
  protected readonly openSpan = openSpan;
  protected readonly spanText = spanText;
  protected readonly freeGroup = freeGroup;
  protected readonly noDeductible = noDeductible;
  protected readonly freeText = freeText;
  protected readonly partial = partial;
  protected readonly hospitalPaidText = hospitalPaidText;
  protected readonly shownValue = shownValue;
  protected readonly paidAtCost = paidAtCost;
  protected readonly split = ['medicarePayment', 'patientResponsibility'] as const;
  protected readonly groups = computed(() => groups(this.lines(), this.totals()));
  /** Whether there is a total for a line to be left out of. */
  protected readonly totaled = computed(() =>
    this.groups().some((g) => {
      const total = g.totals.get('allowed');
      return !!total && shownValue(total).status === 'available';
    }),
  );
  protected readonly unpriced = computed(() =>
    this.lines().filter((l) => l.estimates.length === 0),
  );

  protected readonly glossary = inject(GlossaryService);
  protected readonly rules = inject(RuleNames);
  protected readonly store = inject(WorksheetStore);
  private readonly account = inject(AccountService);
  private readonly preference = inject(DescriptionPreference);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly narrow = narrowWindow();

  /** The claims the lines are paid on, each with what it comes to: one, or one for each payee (PS-04). */
  protected readonly claims = computed(() => claims(this.lines(), this.totals()));
  protected readonly apart = computed(() => this.claims().length > 1);
  /** Whether there are lines to list: one line's amounts are already below its total. */
  protected readonly listed = computed(() => this.lines().length > 1 && this.groups().length > 0);
  /** Whether the claims have room beside each other: one fee schedule in each. */
  protected readonly beside = computed(
    () => this.apart() && !this.accordion() && this.claims().every((c) => c.groups.length === 1),
  );

  protected readonly systems = computed(() => [...new Set(this.groups().map((g) => g.system))]);

  /**
   * What several parts of one claim are: its fee schedules, or one's amounts for each answer, or for the one given;
   * empty for one part, and for several claims, which each say it under their lines.
   */
  protected readonly breakdown = computed(() =>
    this.apart()
      ? ''
      : this.systems().length > 1
        ? 'Breakdown by fee schedule'
        : this.groups().length > 1
          ? 'The amount for each answer'
          : this.questions()
            ? 'The amount for your answer'
            : '',
  );

  /** Several payment systems on a narrow screen take turns, never compressed columns (RESP-02); so do more than two anywhere. */
  protected readonly accordion = computed(
    () => (this.narrow() && this.groups().length > 1) || this.groups().length > 2,
  );

  /** A claim's only fee schedule has nothing to take turns with. */
  protected folds(claim: Claim): boolean {
    return this.accordion() && claim.groups.length > 1;
  }

  /** What the claim leaves open, so that the estimate has an amount for each answer. */
  protected readonly open = computed(() => {
    const ws = this.store.worksheet();
    return {
      place: ws.setting === '' && decides(this.groups(), 'setting', ['facility', 'nonFacility']),
      status: ws.qpStatus === '' && decides(this.groups(), 'qpStatus', ['qp', 'notQp']),
    };
  });

  /** The questions shown: the open ones, and those answered here, which stay so that the answer can be changed (RES-06). */
  protected readonly asked = computed(() => {
    const [ws, decided] = [this.store.worksheet(), this.store.decided()];
    const priced = this.store.priced()?.worksheet;
    // "Not sure" stays too until it is priced: its request can fail, or be canceled.
    const stays = (field: 'setting' | 'qpStatus', answers: readonly string[]) =>
      decided.has(field) &&
      (priced?.[field] !== ws[field] || answers.includes(ws[field])) &&
      ws.lines.some((line) => {
        const inputs = this.store.needs().get(line.key)?.inputs;
        // A line with an answer of its own does not take the claim's (ADJ-10).
        const own = field === 'qpStatus' && line.qpStatus !== '';
        return !own && typeof inputs === 'object' && inputs.optional.some((i) => i.input === field);
      });
    return {
      place: this.open().place || stays('setting', ['facility', 'nonFacility']),
      status: this.open().status || stays('qpStatus', ['qp', 'notQp']),
    };
  });

  protected readonly questions = computed(() => this.asked().place || this.asked().status);

  /** A folded group's allowed amount, beside its name. */
  protected allowed(group: Group): string | null {
    const total = group.totals.get('allowed');
    const shown = total && shownValue(total);
    return shown?.status === 'available' ? amountText(shown) : null;
  }

  protected changed(id: string): boolean {
    const key = this.store.keyOf(id);
    return !!key && this.store.changedAmounts().has(key);
  }

  protected description(line: Schemas['LineBody']): string | null {
    const item = line.code ? this.store.item(line.code, line.dateOfService) : undefined;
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

  protected asksModifier(steps: readonly Schemas['NextStepBody'][]): boolean {
    return steps.some((s) => s.action === 'enterInput' && s.parameter === 'modifiers');
  }

  protected stepName(step: Schemas['NextStepBody'], line = ''): string {
    return step.action === 'load'
      ? 'Load data and reprice'
      : step.action === 'otherDate'
        ? 'Choose another date'
        : step.action === 'suppliedRate'
          ? 'Use your own rate'
          : step.action === 'webLookup'
            ? `Look up the ${fillsText(step.fills)} on the web · Paid lookup`
            : step.parameter === 'setting'
              ? 'Change the place of service'
              : step.parameter && inputNames[step.parameter]
                ? `Enter ${inputNames[step.parameter] ?? ''}`
                : line
                  ? `Fix line ${line}`
                  : 'Fix the line';
  }

  /** The lines an attention item is about, and the checks it comes from unless its text already names them. */
  protected itemHeading(item: {
    lines: readonly string[];
    checks: readonly string[];
    text: string;
  }): string {
    const names = item.checks
      .map((c) => this.rules.name(c))
      .filter((n) => !item.text.toLowerCase().includes(n.toLowerCase()));
    return [lineNames(item.lines), ...names].join(' · ');
  }

  /**
   * The priced lines a group's amounts on screen leave out, once each with the reason; named by amount only where
   * some amounts include the line. Lines with no estimate at all are said once, above the groups.
   */
  protected left(group: Group, kinds: readonly string[]): string[] {
    const none = new Set(this.unpriced().map((l) => l.id));
    const shown = kinds.filter((k) => group.totals.has(k));
    const found = new Map<string, Map<string, string[]>>();
    for (const kind of shown) {
      for (const x of group.totals.get(kind)?.excluded ?? []) {
        if (none.has(x.line)) {
          continue;
        }
        const texts = found.get(x.line) ?? new Map<string, string[]>();
        texts.set(x.text, [...(texts.get(x.text) ?? []), kind]);
        found.set(x.line, texts);
      }
    }
    const name = (k: string) => amountName(k).charAt(0).toLowerCase() + amountName(k).slice(1);
    return [...found].map(([line, texts]) =>
      [...texts]
        .map(([text, of]) =>
          of.length === shown.length
            ? `Line ${line} not included: ${text}`
            : `Line ${line} not included in the ${listing(of.map(name))}: ${text}`,
        )
        .join(' '),
    );
  }

  /** Labels, but "For priced lines only" where it is said once above. */
  protected unsaid(labels: readonly Schemas['ReasonBody'][]): Schemas['ReasonBody'][] {
    return labels.filter((l) => !this.pricedOnlySaid() || l.reason !== 'priced_lines_only');
  }

  /** "Line 2 has no estimate, so the totals leave it out." */
  protected leftOutText(): string {
    const ids = this.unpriced().map((l) => l.id);
    return ids.length === 1
      ? `Line ${ids[0]} has no estimate, so the totals leave it out.`
      : `Lines ${listing(ids)} have no estimate, so the totals leave them out.`;
  }

  /** Why a line has no amount, but for what its button says already: "Enter the rental month." */
  protected unpressed(l: Lacking): string[] {
    const buttons = new Set(this.usable(l.nextSteps).map((s) => `${this.stepName(s, l.line)}.`));
    return l.texts.filter((text) => !buttons.has(text));
  }

  /** What else needs attention where no line has an amount: not its reason again, nor what could change an amount there is none of. */
  protected besides(group: Group, without: readonly Lacking[]): Attention[] {
    const said = new Set(without.flatMap((l) => l.texts));
    return attention(group).filter(
      (item) =>
        !said.has(item.text) &&
        item.checks.length === 0 &&
        !['before_edits', 'not_covered_indicator'].includes(item.reason),
    );
  }

  /** Moves focus to a line's Estimate unavailable section, with its reason and next steps. */
  protected showUnpriced(lineId: string): void {
    const target = this.document.getElementById(`${this.prefix()}unpriced-${lineId}`);
    bringIntoView(target, 'start');
  }

  /** The Part B deductible as entered for the estimate on screen, by year. */
  protected readonly deductibles = computed(() => this.store.priced()?.worksheet.deductible ?? {});

  /** Moves focus to the worksheet's deductible setting for the first year priced and not entered (ADJ-07). */
  protected enterDeductible(dates: readonly string[]): void {
    const year = unknownDeductibleYear(dates, this.deductibles()) ?? '';
    const target =
      this.document.getElementById(`deductible-${year}`) ??
      this.document.querySelector<HTMLElement>('.deductible select');
    bringIntoView(target, 'center');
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
          bringIntoView(field, 'center');
        },
        { injector: this.injector },
      );
      return;
    }
    const field = step.action === 'otherDate' ? 'dateOfService' : (step.parameter ?? '');
    const id =
      field === 'setting'
        ? 'setting'
        : field === 'location' || field === 'zip' || !key
          ? 'worksheet-zip'
          : `${field}-${key}`;
    const target =
      this.document.getElementById(id) ??
      (key ? this.document.getElementById(`code-${key}`) : null);
    bringIntoView(target, 'center');
  }
}
