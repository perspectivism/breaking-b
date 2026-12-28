import {
  Component,
  DOCUMENT,
  DestroyRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { DescriptionPreference } from '../core/descriptions';
import { Status } from '../shared/status';
import type { Priced } from '../worksheet/worksheet-store';
import { exportCsv } from '../worksheet/rows';
import { WorksheetStore } from '../worksheet/worksheet-store';
import { hasUploadMarks, request } from '../worksheet/model';
import { LookupPanel } from '../lookup/lookup-panel';
import { AskBox } from './ask-box';
import { CompareDates, apart } from './compare-dates';
import { Coverage } from './coverage';
import { EstimateSet } from './estimate-set';
import { Offer } from './offer';
import { RuleNames } from './sources';
import {
  checkWord,
  dataText,
  dollars,
  fillsText,
  anyAllowed,
  pricedOnly,
  signed,
  systemName,
  whyUnpriced,
} from './view';
import { bringIntoView } from '../shared/bring-into-view';

/**
 * The result (RES-06): amounts and the attention list first, the math one click away on each line, then the full
 * check list, charge review and documents, and the note (RES-05). Estimate unavailable states and the
 * reference-date offer (RES-04, ENG-12) sit where the amounts would be. While edits are pending it is labeled
 * Last priced estimate (WS-07).
 */
@Component({
  selector: 'app-results',
  imports: [AskBox, CompareDates, Coverage, EstimateSet, LookupPanel, Offer, Status],
  styleUrl: './results.scss',
  template: `
    <section aria-labelledby="estimate-heading">
      <!-- Where the page comes to rest after pricing, so the next claim is one press away (WS-07). -->
      <div class="top">
        <h2 id="estimate-heading" tabindex="-1">Estimate</h2>
        @if (priced()) {
          <button
            type="button"
            [attr.aria-disabled]="store.inFlight() || !store.clearable()"
            (click)="next.emit($event)"
          >
            <span aria-hidden="true">+</span> Start a new claim
          </button>
        }
      </div>
      <div class="loading" role="status">
        @if (store.dataLoad(); as d) {
          <p>{{ d.text }}</p>
          @for (reason of d.reasons; track reason) {
            <p><app-status kind="caution">Not loaded</app-status> {{ reason }}</p>
          }
        }
      </div>
      @if (priced(); as p) {
        @if (!current()) {
          <div class="pending">
            <p>
              <app-status kind="info">Last priced estimate</app-status>
              Changes pending: the amounts below are for the inputs before your changes.
            </p>
            <button
              type="button"
              [attr.aria-disabled]="store.inFlight()"
              (click)="store.price(true)"
            >
              Reprice
            </button>
          </div>
        }
        @if (store.lookup(); as items) {
          <app-lookup-panel
            [request]="lookupRequest()"
            [items]="items"
            (closed)="store.closeLookup()"
            (rate)="useFinding($event.finding, $event.use)"
          />
        }
        @if (p.outcome.kind === 'unpriced') {
          @let u = p.outcome.result;
          <div class="unavailable">
            <h3>
              <app-status kind="muted">{{
                whyUnpriced(u).text === 'Paid at cost' ? 'Paid at cost' : 'Estimate unavailable'
              }}</app-status>
            </h3>
            <!-- What is wrong, then the way to put it right; what CMS says of the code comes last. -->
            <p class="lead">{{ u.detail }}</p>
            @let key = store.keyOf(u.line ?? '1');
            @for (m of store.modifierFixes(key); track m.join(' ')) {
              <button
                type="button"
                class="primary"
                [attr.aria-disabled]="store.inFlight()"
                (click)="store.addModifiers(key!, m)"
              >
                Add {{ m.join(' ') }} and reprice
              </button>
            }
            <!-- A typed rate the reply refused is said here too, where the person is looking (ENG-13). -->
            @for (refused of u.refusedRates ?? []; track refused.line) {
              <p><app-status kind="caution">Your rate</app-status> {{ refused.text }}</p>
            }
            @if (u.availablePricingDates.length > 0) {
              <p class="hint">Available pricing dates: {{ ranges(u.availablePricingDates) }}</p>
            }
            @if (dataText(u.data?.outcome); as text) {
              <p>{{ text }}</p>
            }
            @if (loadStep(u.nextSteps); as step) {
              <button
                type="button"
                class="primary"
                [attr.aria-disabled]="store.dataLoad()?.busy || store.inFlight()"
                (click)="store.loadAndReprice(step)"
                aria-describedby="load-files-hint"
              >
                Load data and reprice
              </button>
              <p class="hint" id="load-files-hint">
                {{ loadText(step) }}
              </p>
            }
            @if (u.offer; as offer) {
              <app-offer [offer]="offer" [said]="u.detail" />
            }
            @if (hasOtherDate(u.nextSteps)) {
              <button type="button" (click)="chooseDate(u.line)">Choose another date</button>
            }
            @if (asksSetting(u.nextSteps)) {
              <button type="button" (click)="chooseSetting()">Change the place of service</button>
            }
            @if (rateStep(u.nextSteps); as step) {
              <button type="button" (click)="useRate(u.line, step.value ?? '')">
                Use your own rate
              </button>
            }
            @if (lookupStep(u.nextSteps); as step) {
              <button
                type="button"
                (click)="store.openLookup([{ line: u.line ?? '1', fields: [...step.fills] }])"
              >
                Look up the {{ fillsText(step.fills) }} on the web · Paid lookup
              </button>
            }
            @if (u.coverage; as c) {
              @if (c.source || c.notCovered) {
                <app-coverage [coverage]="c" />
              }
            }
          </div>
          @if (account.aiOn() && ask(); as a) {
            <app-ask-box
              [request]="a.request"
              [bundleId]="a.bundleId"
              [lineIds]="a.lineIds"
              [unpricedLines]="a.unpricedLines"
              [partialLines]="a.partialLines"
              [uploadMarked]="a.uploadMarked"
              [lookups]="bulkLookup()"
              (lookup)="store.openLookup($event)"
            />
          }
        } @else {
          @let r = p.outcome.result;
          @for (label of others(r); track label.reason) {
            <p>
              <app-status kind="caution">{{ label.text }}</app-status>
            </p>
          }
          @if (r.offer; as offer) {
            <app-offer [offer]="offer" />
          }
          @if (bulkLookup().length > 1) {
            <button type="button" (click)="store.openLookup(bulkLookup())">
              Look up missing information · Paid lookup
            </button>
          }
          <app-estimate-set
            [lines]="r.lines"
            [totals]="r.totals"
            [note]="r.note"
            [leftOut]="pricedOnly(r)"
            [pricedOnlySaid]="saysPricedOnly(r)"
            [refused]="r.refusedRates"
            [noEarlier]="r.offer?.refused ?? []"
            prefix=""
          />
          <div class="export">
            <button type="button" (click)="exportLines(r)">Export CSV</button>
            <span role="status">{{ exported() }}</span>
          </div>
          @if (r.provisional; as prov) {
            <section class="other" aria-labelledby="provisional-heading">
              <h3 id="provisional-heading">Estimate with earlier rates</h3>
              @for (label of others(prov); track label.reason) {
                <p>
                  <app-status kind="caution">{{ label.text }}</app-status>
                </p>
              }
              <app-estimate-set
                [lines]="prov.lines"
                [totals]="prov.totals"
                [note]="r.note"
                [leftOut]="pricedOnly(prov)"
                [pricedOnlySaid]="saysPricedOnly(prov)"
                [noEarlier]="r.offer?.refused ?? []"
                prefix="provisional-"
              />
              <button
                type="button"
                [attr.aria-disabled]="store.inFlight()"
                (click)="store.dropOffer()"
              >
                Show only the requested date
              </button>
            </section>
          }
          @if (r.supplied; as sup) {
            <section class="other" aria-labelledby="supplied-heading">
              <h3 id="supplied-heading">Estimate using your supplied rate</h3>
              @for (label of others(sup); track label.reason) {
                <p>
                  <app-status kind="info">{{ label.text }}</app-status>
                </p>
              }
              <app-estimate-set
                [lines]="sup.lines"
                [totals]="sup.totals"
                [note]="r.note"
                [leftOut]="pricedOnly(sup)"
                [pricedOnlySaid]="saysPricedOnly(sup)"
                prefix="supplied-"
              />
            </section>
          }
          @if (account.aiOn() && ask(); as a) {
            <app-ask-box
              [request]="a.request"
              [bundleId]="a.bundleId"
              [lineIds]="a.lineIds"
              [unpricedLines]="a.unpricedLines"
              [partialLines]="a.partialLines"
              [uploadMarked]="a.uploadMarked"
              [lookups]="bulkLookup()"
              (lookup)="store.openLookup($event)"
            />
          }
          <details class="below">
            <summary>Checks</summary>
            <div class="scroll" tabindex="0" role="region" aria-label="Checks by line">
              <table>
                <caption class="visually-hidden">
                  Checks by line
                </caption>
                <thead>
                  <tr>
                    <th scope="col">Line</th>
                    <th scope="col">Check</th>
                    <th scope="col">Status</th>
                    <th scope="col">Why</th>
                    <th scope="col">Found</th>
                  </tr>
                </thead>
                <tbody>
                  @for (row of checks(); track $index) {
                    <tr>
                      <td>
                        <strong>{{ row.code }}</strong>&ngsp;<span class="which">{{
                          row.rest
                        }}</span>
                      </td>
                      <th scope="row">{{ rules.name(row.check.check) }}</th>
                      <td>{{ checkWord(row.check.status) }}</td>
                      <td>
                        @for (reason of row.check.reasons; track reason.reason) {
                          <p>{{ reason.text }}</p>
                        }
                      </td>
                      <td>
                        @for (finding of row.check.findings; track $index) {
                          <p>
                            {{ finding.text }}
                            @if (finding.source?.row) {
                              Row {{ finding.source?.row }} of {{ finding.source?.file }}.
                            }
                          </p>
                        }
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </details>
          <details class="below">
            <summary>Charge review</summary>
            @if (charges().length > 0) {
              <div class="scroll" tabindex="0" role="region" aria-label="Charge review by line">
                <table>
                  <caption class="visually-hidden">
                    Charge review by line
                  </caption>
                  <thead>
                    <tr>
                      <th scope="col">Line</th>
                      <th scope="col">Result</th>
                      <th scope="col" class="amount">Charge</th>
                      <th scope="col" class="amount">Fee schedule amount</th>
                      <th scope="col" class="amount">Allowed amount</th>
                      <th scope="col" class="amount">Difference from fee schedule</th>
                    </tr>
                  </thead>
                  <tbody>
                    @for (row of charges(); track $index) {
                      <tr>
                        <td>
                          <strong>{{ row.code }}</strong>&ngsp;<span class="which">{{
                            row.rest
                          }}</span>
                        </td>
                        <td>{{ row.review.reason.text }}</td>
                        <td class="amount">{{ money(row.review.charge) }}</td>
                        <td class="amount">{{ money(row.review.feeSchedule) }}</td>
                        <td class="amount">{{ money(row.review.allowed) }}</td>
                        <td class="amount" [class.look]="row.look">{{ row.difference }}</td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            } @else {
              <p class="hint">
                {{
                  charged()
                    ? 'No line with a charge has an estimate to compare it with.'
                    : 'Enter a charge on a line to compare it with the fee schedule amount.'
                }}
              </p>
            }
          </details>
          <details class="below">
            <summary>Compare dates</summary>
            <app-compare-dates [worksheet]="p.worksheet" />
          </details>
          <details class="below">
            <summary>Documents</summary>
            <ul>
              @for (d of documents(); track d.key) {
                <li>
                  @if (d.url) {
                    <a [href]="d.url" rel="noopener noreferrer" target="_blank">{{ d.text }}</a>
                  } @else {
                    {{ d.text }}
                  }
                </li>
              }
            </ul>
          </details>
          @for (n of r.notes; track n.reason) {
            <p class="note">{{ n.text }}</p>
          }
          <p class="note">{{ r.note }}</p>
        }
      } @else {
        <p class="empty">{{ store.unpriced() }}</p>
      }
    </section>
  `,
})
export class Results {
  /** The next claim was asked for, with the press that did. */
  readonly next = output<Event>();
  readonly priced = input.required<Priced | null>();
  readonly current = input.required<boolean>();

  protected readonly store = inject(WorksheetStore);
  protected readonly account = inject(AccountService);
  protected readonly rules = inject(RuleNames);
  protected readonly checkWord = checkWord;
  private readonly document = inject(DOCUMENT);
  private readonly preference = inject(DescriptionPreference);
  private readonly injector = inject(Injector);
  protected readonly exported = signal('');

  constructor() {
    // The estimate a Price asked for, once on screen: in view, with focus on its heading (WS-07). It waits here when
    // the results code loads after the estimate arrives.
    effect(() => {
      if (!this.store.revealPending()) {
        return;
      }
      this.store.revealPending.set(false);
      afterNextRender(
        () => {
          const heading = this.document.getElementById('estimate-heading');
          bringIntoView(heading, 'start');
        },
        { injector: this.injector },
      );
    });
    // A new estimate that removed the focused button, such as Load data and reprice, leaves focus on the estimate
    // rather than the page, without moving it. Only then: focus the person put on the page itself stays there.
    let focused: Element | null = null;
    const follow = (event: FocusEvent) => {
      focused = event.target instanceof Element ? event.target : null;
    };
    // Focus that left for the page while its element stays, as when the person clicks text, was put there on purpose.
    const left = (event: FocusEvent) => {
      const from = event.target;
      if (event.relatedTarget === null && from instanceof Element) {
        setTimeout(() => {
          // A window or tab switch keeps the element focused: only focus the person moved counts.
          if (from.isConnected && focused === from && this.document.activeElement !== from) {
            focused = null;
          }
        });
      }
    };
    this.document.addEventListener('focusin', follow);
    this.document.addEventListener('focusout', left);
    inject(DestroyRef).onDestroy(() => {
      this.document.removeEventListener('focusin', follow);
      this.document.removeEventListener('focusout', left);
    });
    effect(() => {
      this.priced();
      afterNextRender(
        () => {
          if (
            this.document.activeElement === this.document.body &&
            focused &&
            !focused.isConnected
          ) {
            this.document.getElementById('estimate-heading')?.focus({ preventScroll: true });
          }
        },
        { injector: this.injector },
      );
    });
  }

  private readonly result = computed(() => {
    const outcome = this.priced()?.outcome;
    return outcome?.kind === 'priced' ? outcome.result : null;
  });

  protected readonly fillsText = fillsText;

  /** The inputs last priced, which a web lookup's lines refer to (AI-04). */
  protected readonly lookupRequest = computed(() => {
    const priced = this.priced();
    return priced ? request(priced.worksheet).body : null;
  });

  /**
   * **Look up missing information** (AI-04): every line whose result offers a web lookup, with the fields each fills,
   * for one preview. Offered when more than one line has something to look up.
   */
  protected readonly bulkLookup = computed(() =>
    this.account.webLookupOn()
      ? (this.result()?.lines ?? []).flatMap((line) => {
          const fills = new Set(
            [...line.attention, ...line.estimates.flatMap((e) => e.attention)]
              .flatMap((a) => a.nextSteps)
              .filter((s) => s.action === 'webLookup')
              .flatMap((s) => s.fills),
          );
          return fills.size > 0 ? [{ line: line.id, fields: [...fills] }] : [];
        })
      : [],
  );

  protected lookupStep(steps: readonly Schemas['NextStepBody'][]): Schemas['NextStepBody'] | null {
    return this.account.webLookupOn()
      ? (steps.find((s) => s.action === 'webLookup') ?? null)
      : null;
  }

  /** Use this rate, or stop using it (ENG-13): the line prices again with the finding's rate. */
  protected useFinding(finding: Schemas['FindingBody'], use: boolean): void {
    const key = finding.line ? this.store.keyOf(finding.line) : null;
    if (key) {
      this.store.useFinding(key, use ? finding.id : '');
    }
  }

  /** What Load data and reprice loads, in a sentence (ADR 0045). */
  protected loadText(step: Schemas['NextStepBody']): string {
    const count = step.request?.body.releaseIds?.length ?? 0;
    return count === 1
      ? "Loads the Medicare release this line's payment rules read for its date."
      : `Loads all ${String(count)} Medicare releases this line's payment rules read for its date, in one step.`;
  }

  /** What Ask about this price is about: the inputs last priced, whatever was edited since (WS-07, WS-05). */
  protected readonly ask = computed(() => {
    const priced = this.priced();
    if (!priced) {
      return null;
    }
    const outcome = priced.outcome;
    const lines = outcome.kind === 'priced' ? outcome.result.lines : [];
    const only = outcome.kind === 'unpriced' ? [outcome.result.line ?? '1'] : [];
    return {
      request: request(priced.worksheet).body,
      bundleId: outcome.kind === 'priced' ? (outcome.result.bundleId ?? null) : null,
      lineIds: outcome.kind === 'priced' ? lines.map((l) => l.id) : only,
      unpricedLines:
        outcome.kind === 'priced' ? lines.filter((l) => l.unavailable).map((l) => l.id) : only,
      partialLines: lines
        .filter(
          (l) =>
            !l.unavailable &&
            l.estimates.some((e) =>
              Object.values(e.amounts).some((a) => a.status === 'unavailable'),
            ),
        )
        .map((l) => l.id),
      uploadMarked: hasUploadMarks(priced.worksheet),
    };
  });

  private readonly estimates = computed(() =>
    (this.result()?.lines ?? []).flatMap((line) =>
      line.estimates.map((estimate) => ({ line, estimate })),
    ),
  );

  protected readonly checks = computed(() =>
    this.estimates().flatMap(({ line, estimate }) =>
      estimate.checks.map((check) => ({
        ...this.which(line, estimate),
        check,
      })),
    ),
  );

  /** Whether a line has a charge at all, with an estimate or without. */
  protected readonly charged = computed(() =>
    (this.result()?.lines ?? []).some((line) => (line.input.charge ?? '') !== ''),
  );

  /** Each charge entered beside its estimate; one that is not compared says why (CHG-01). */
  protected readonly charges = computed(() =>
    this.estimates()
      .filter(({ estimate }) => estimate.facts.chargeReview.charge)
      .map(({ line, estimate }) => {
        const review = estimate.facts.chargeReview;
        return {
          ...this.which(line, estimate),
          review,
          difference: review.difference ? signed(review.difference, dollars) : '',
          // Charging more than the fee schedule is ordinary. Charging less than Medicare would allow, or more than the
          // limiting charge, is what a biller has to see (CHG-01).
          look: ['charge_below', 'charge_above_limiting'].includes(review.reason.reason),
        };
      }),
  );

  /** A line's code and modifiers, then its number and which of its estimates one is, where it has several. */
  private which(line: Schemas['LineBodyResult'], estimate: Schemas['EstimateBody']) {
    const own = line.estimates.filter((e) => e.paymentSystem === estimate.paymentSystem);
    return {
      code: [line.input.code, ...(line.input.modifiers ?? [])].join(' '),
      rest: [
        `line\u00a0${line.id}`,
        ...(line.estimates.length > 1 ? [systemName(estimate.paymentSystem)] : []),
        ...apart(own, estimate),
      ].join(', '),
    };
  }

  /** The documents and data files the result cites, each once (EXP-03). */
  protected readonly documents = computed(() => {
    const found = new Map<string, { key: string; text: string; url: string | null }>();
    for (const { estimate } of this.estimates()) {
      for (const step of estimate.trace ?? []) {
        for (const value of [...step.inputs, ...step.facts]) {
          const s = value.source;
          if (s.kind === 'policy' && s.url) {
            found.set(s.url, { key: s.url, text: s.title ?? s.name ?? s.url, url: s.url });
          } else if (s.kind === 'file' && s.sourceId) {
            const key = `${s.sourceId}|${s.file ?? ''}`;
            const text = [`CMS ${s.dataset ?? 'data'}`, s.release, s.file]
              .filter(Boolean)
              .join(', ');
            found.set(key, { key, text, url: null });
          }
        }
      }
    }
    return [...found.values()].sort((a, b) => a.text.localeCompare(b.text));
  });

  /** Downloads the estimate on screen; while edits are pending each row says Last priced estimate (WS-07). */
  protected exportLines(result: Schemas['PriceResponse']): void {
    const describe = (code: string, date: string | null | undefined): string => {
      const item = this.store.item(code, date);
      return item ? this.preference.primary(item) : '';
    };
    const label = this.current() ? '' : 'Last priced estimate';
    const text = exportCsv(result, describe, label);
    const url = URL.createObjectURL(new Blob([text], { type: 'text/csv;charset=utf-8' }));
    const link = this.document.createElement('a');
    link.href = url;
    link.download = 'breaking-b-estimate.csv';
    link.click();
    setTimeout(() => {
      URL.revokeObjectURL(url);
    });
    const count = result.lines.length;
    this.exported.set(`Exported ${String(count)} ${count === 1 ? 'line' : 'lines'}.`);
  }

  protected money(value: string | null | undefined): string {
    return value ? dollars(value) : '';
  }

  protected ranges(ranges: readonly Schemas['DateRangeBody'][]): string {
    return ranges.map((r) => (r.from === r.to ? r.from : `${r.from} to ${r.to}`)).join(', ');
  }

  protected hasOtherDate(steps: readonly Schemas['NextStepBody'][]): boolean {
    return steps.some((s) => s.action === 'otherDate');
  }

  protected readonly dataText = dataText;

  protected readonly pricedOnly = pricedOnly;
  protected readonly whyUnpriced = whyUnpriced;

  /** A set's labels, but the one its estimate set says, and what could change an amount where there is none. */
  protected others(set: {
    lines: readonly Schemas['LineBodyResult'][];
    labels: readonly Schemas['ReasonBody'][];
  }): Schemas['ReasonBody'][] {
    const said = pricedOnly(set).length > 0;
    const priced = anyAllowed(set);
    return set.labels.filter((l) =>
      l.reason === 'priced_lines_only' ? priced && !said : priced || l.reason !== 'before_edits',
    );
  }

  /** Whether the set says "For priced lines only" once, above its estimate or in its note on lines left out. */
  protected saysPricedOnly(set: { labels: readonly Schemas['ReasonBody'][] }): boolean {
    return set.labels.some((l) => l.reason === 'priced_lines_only');
  }

  /** Whether the code is listed only for a facility setting, which the worksheet asks for (PS-04). */
  protected asksSetting(steps: readonly Schemas['NextStepBody'][]): boolean {
    return steps.some((s) => s.action === 'enterInput' && s.parameter === 'setting');
  }

  protected chooseSetting(): void {
    const field = this.document.getElementById('setting');
    bringIntoView(field, 'center');
  }

  protected loadStep(steps: readonly Schemas['NextStepBody'][]): Schemas['NextStepBody'] | null {
    return steps.find((s) => s.action === 'load') ?? null;
  }

  /** The offer of a typed rate, preferring one that names its payment system (ENG-13). */
  protected rateStep(steps: readonly Schemas['NextStepBody'][]): Schemas['NextStepBody'] | null {
    const offered = steps.filter((s) => s.action === 'suppliedRate');
    return offered.find((s) => s.value) ?? offered.at(0) ?? null;
  }

  protected useRate(line: string | null | undefined, system: string): void {
    const key = line ? this.store.keyOf(line) : null;
    if (key) {
      this.store.offerRate(key, system);
      afterNextRender(
        () => {
          const field = this.document.getElementById(`suppliedRate-${key}`);
          bringIntoView(field, 'center');
        },
        { injector: this.injector },
      );
    }
  }

  protected chooseDate(line: string | null | undefined): void {
    const key = line ? this.store.keyOf(line) : null;
    const field = this.document.getElementById(key ? `dateOfService-${key}` : 'worksheet-zip');
    bringIntoView(field, 'center');
  }
}
