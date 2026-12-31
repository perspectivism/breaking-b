import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, DestroyRef, ElementRef, inject, input, output } from '@angular/core';
import {
  amountText,
  type Claim,
  claimPaysNothing,
  claims,
  groups,
  paidSeparately,
  partial,
  isSettled,
  paidAtCost,
  paysNoPart,
  shownValue,
  spanParts,
  spanText,
  systemName,
  totalMeans,
  whyUnpriced,
  whyNoAmount,
  withoutText,
} from '../results/view';
import { Patience } from '../api/patience';
import { DataWatch } from '../core/data-watch';
import { KeepsHeight } from '../shared/keeps-height';
import { LineRates } from './line-rates';
import { WorksheetStore } from './worksheet-store';

const finals = {
  cost: {
    heading: 'Paid at cost',
    text: 'Medicare pays this hospital its cost for everything here, so there is no amount to estimate.',
  },
  nothing: {
    heading: 'Medicare pays nothing',
    text: 'Medicare pays nothing for this claim. The reasons are below.',
  },
  both: {
    heading: 'Nothing to estimate',
    text: 'Medicare pays this hospital its cost for some lines and nothing for the others. The reasons are below.',
  },
} as const;

/** What stands in place of a claim's total. */
const amountless = (claim: Claim) =>
  claimPaysNothing(claim) ? 'Medicare pays nothing' : 'No total yet';

/** How much of a narrow window's height the panel may take along its bottom. */
const mostOfTheWindow = 0.6;

/** How many things to do the panel names; the rest are counted. */
const mostNamed = 3;

/** The first things to do, and how many more there are. */
const named = (todo: readonly string[]): readonly string[] => {
  const more = todo.length - mostNamed;
  return more > 0 ? [...todo.slice(0, mostNamed), `And ${String(more)} more.`] : todo;
};

export const todoText = (todo: readonly string[]): string => named(todo).join(' ');

/**
 * The claim at a glance and its one main button (WS-07, WS-09): the claim's estimated total once priced, and who pays it,
 * or how far the lines are before that; what is happening; and what to do when there is nothing to price. Beside the
 * lines on a wide screen, and along the bottom of the window on a narrow one.
 */
@Component({
  selector: 'app-price-panel',
  imports: [KeepsHeight, NgTemplateOutlet],
  styleUrl: './price-panel.scss',
  template: `
    <aside class="panel" aria-label="Claim summary">
      <div
        class="figures"
        [class.dim]="store.markers().pending"
        [class.claims]="apart().length > 0"
        [class.many]="apart().length > 3"
        [style.--need]="need()"
        [appKeepsHeight]="keeps()"
      >
        <!-- The claim's total, or its range where an answer decides (WS-09). -->
        @if (claim(); as c) {
          <div class="fade">
            <p>
              <span class="caption">Estimated total</span>
              <span
                class="total"
                [class.small]="c.allowed.low !== c.allowed.high"
                [style.--all]="spanText(c.allowed).length"
              >
                <ng-container
                  [ngTemplateOutlet]="amount"
                  [ngTemplateOutletContext]="{ $implicit: c.allowed }"
                />
              </span>
              <span class="caption more" [class.answer]="c.choice">{{
                c.choice ? 'Answer “Which one applies?” below to narrow it.' : totalMeans(c)
              }}</span>
            </p>
            @if (withoutText(c); as text) {
              <p class="caption">{{ text }}</p>
            }
            <!-- Single amounts only: ranges make the panel too tall, and the estimate shows them at its top. -->
            <ng-container [ngTemplateOutlet]="split" [ngTemplateOutletContext]="{ $implicit: c }" />
          </div>
        }
        <!-- The hospital's claim beside the clinician's, each with its own total (PS-04). -->
        @if (apart().length > 0) {
          @for (c of apart(); track c.key) {
            <div class="fade" [class.tall]="tall()">
              <p>
                <span class="caption">{{ c.name }}</span>
                <span
                  class="total small"
                  [style.--all]="c.total ? spanText(c.total.allowed).length : null"
                >
                  @if (c.total; as t) {
                    <ng-container
                      [ngTemplateOutlet]="amount"
                      [ngTemplateOutletContext]="{ $implicit: t.allowed }"
                    />
                  } @else {
                    {{ amountless(c) }}
                  }
                </span>
              </p>
              @if (c.total; as t) {
                @if (withoutText(t); as text) {
                  <p class="caption without">{{ text }}</p>
                }
                <ng-container
                  [ngTemplateOutlet]="split"
                  [ngTemplateOutletContext]="{ $implicit: t }"
                />
              }
            </div>
          }
          @if (onNone(); as text) {
            <p class="caption without">{{ text }}</p>
          }
          <!-- On a phone, in place of each claim's own: the estimate names the lines. -->
          @if (leavesOut()) {
            <p class="caption some">Not every line is included. See below.</p>
          }
          <p class="caption more">{{ paidSeparately }}</p>
        }
        <!-- Payments that are not one total, such as amounts of two dates, each with its own amount and two at most, so the
             panel never covers the claim (ENG-09). -->
        @for (figure of totals().length > 2 ? [] : totals(); track figure.key) {
          <p class="fade">
            <span class="caption">Medicare allows{{ figure.name ? ', ' + figure.name : '' }}</span>
            <span class="total" [class.small]="figure.choice || totals().length > 1">{{
              figure.amount
            }}</span>
            @if (figure.choice) {
              <span class="caption more">Which one applies? See below.</span>
            } @else if (figure.partial) {
              <span class="caption">for the lines with a price</span>
            }
          </p>
        }
        @if (totals().length > 2) {
          <p class="fade">
            <span class="caption">Medicare pays under</span>
            <span class="total small">{{ totals().length }} fee schedules</span>
            <span class="caption more">Each has its own amount below.</span>
          </p>
        }
        @if (why(); as text) {
          <p class="caption more">{{ text }}</p>
        }
        @if (!claim() && apart().length === 0 && totals().length === 0) {
          <p class="heading">{{ heading() }}</p>
          <!-- What is missing, by name; marked once Price claim was pressed without it. -->
          @if (missing().length > 0) {
            <ul class="caption progress todo" [class.asked]="listed()">
              @for (item of missing(); track $index) {
                <li>{{ item }}</li>
              }
            </ul>
          } @else {
            <p class="caption progress">{{ progress() }}</p>
          }
        }
      </div>
      <div class="go">
        <button
          id="price"
          type="button"
          aria-keyshortcuts="Control+Enter Meta+Enter"
          [attr.aria-disabled]="store.inFlight() || waiting()"
          (click)="price.emit()"
        >
          {{ waiting() ? 'Waiting for Medicare’s files…' : store.action() }}
        </button>
        <!-- One cell under the button for Changes pending, or the progress and Cancel while pricing: nothing moves, and a
             second press never lands on Cancel. -->
        <div class="state">
          <p role="status">
            @if (store.priced() && store.markers().pending && !store.inFlight()) {
              Changes pending
            }
          </p>
          <span class="busy" [class.idle]="!store.inFlight()">
            <span role="status">
              @if (store.inFlight()) {
                <span class="delayed">
                  @if (patience.starting()) {
                    <!-- The one wait here that can be long: a ring that turns shows that it goes on. -->
                    <span class="spinner" aria-hidden="true"></span>
                  }
                  <span>{{ patience.starting() ? 'Breaking B is starting…' : 'Pricing…' }}</span>
                </span>
              }
            </span>
            <button type="button" class="link" (click)="canceled.emit()">Cancel</button>
          </span>
        </div>
      </div>
      <ng-content />
      <p role="status" class="newer">
        @if (newer()) {
          Medicare’s prices were updated after this estimate. Reprice claim to use the new ones.
        }
      </p>
      <div role="alert">
        @if (notice() || store.failure()) {
          <p class="notice enter" [class.listed]="listed()">{{ notice() || store.failure() }}</p>
        }
      </div>
    </aside>
    <!-- Who pays a claim's total. -->
    <ng-template #split let-c>
      @if (!c.choice && !c.deductible && c.split.length > 0) {
        <dl class="split more">
          @for (part of c.split; track part.name) {
            <div>
              <dt>{{ part.name }}</dt>
              <dd>{{ spanText(part) }}</dd>
            </div>
          }
        </dl>
        @if (c.differs) {
          <p class="caption more">{{ c.differs }}</p>
        }
      }
    </ng-template>
    <ng-template #amount let-span>
      @for (part of spanParts(span); track $index) {
        {{ $first ? '' : ' ' }}<span class="part" [style.--chars]="part.length">{{ part }}</span>
      }
    </ng-template>
  `,
})
export class PricePanel {
  protected readonly store = inject(WorksheetStore);
  protected readonly patience = inject(Patience);
  private readonly rates = inject(LineRates);
  private readonly watch = inject(DataWatch);
  /** Why Price did nothing, and what to do. */
  readonly notice = input('');
  /** What to enter, correct or choose before the claim can be priced, or priced whole. */
  readonly todo = input<readonly string[]>([]);
  readonly price = output();
  readonly canceled = output();

  constructor() {
    // What the keyboard brings into view stops above the panel, however much it says (WCAG 2.4.11; styles.scss).
    if (typeof ResizeObserver === 'function') {
      const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
      const page = host.ownerDocument.documentElement;
      // One that would fill most of the window, as with very large text or zoom, lies in the page below the lines instead.
      const place = () => {
        const fills = host.offsetHeight > window.innerHeight * mostOfTheWindow;
        host.classList.toggle('in-page', fills);
        page.style.setProperty('--panel-height', `${String(fills ? 0 : host.offsetHeight)}px`);
      };
      const observer = new ResizeObserver(place);
      observer.observe(host);
      window.addEventListener('resize', place);
      inject(DestroyRef).onDestroy(() => {
        observer.disconnect();
        window.removeEventListener('resize', place);
        page.style.removeProperty('--panel-height');
      });
    }
  }

  protected readonly amountless = amountless;
  protected readonly spanText = spanText;
  protected readonly paidSeparately = paidSeparately;
  protected readonly totalMeans = totalMeans;
  protected readonly spanParts = spanParts;
  /** The claim priced, while an answer decides an amount here: the panel keeps its height, so an answer moves nothing (RES-06). */
  protected readonly keeps = computed(() => {
    const choice = [this.claim(), ...this.apart().map((c) => c.total)].some((t) => t?.choice);
    return choice || this.store.decided().size > 0
      ? (this.store.priced()?.worksheet.lines ?? []).map((l) => `${l.key} ${l.code}`).join()
      : null;
  });
  protected readonly withoutText = withoutText;

  private readonly claims = computed(() => {
    const outcome = this.store.priced()?.outcome;
    return outcome?.kind === 'priced' ? claims(outcome.result.lines, outcome.result.totals) : [];
  });

  /** The claim's one total, where it has one. */
  protected readonly claim = computed(() => {
    const found = this.claims();
    return found.length === 1 ? found[0].total : null;
  });

  /** The width that has room for each claim's name with its amount beside it, by their letters in a phone's sizes. */
  protected readonly need = computed(() => {
    const widths = this.apart().map((c) => {
      const amount = c.total ? spanText(c.total.allowed) : amountless(c);
      return c.name.length * 0.47 + amount.length * 0.78 + 0.75;
    });
    return widths.length > 0 ? `${Math.max(...widths).toFixed(2)}rem` : null;
  });

  /** Why the amounts shown are not one total. */
  protected readonly why = computed(() => {
    const found = this.claims();
    return found.length === 1 && this.totals().length > 1 ? found[0].why : '';
  });

  /** The claims of a facility's patient, one for each payee; none where there is one claim, or none has an amount. */
  protected readonly apart = computed(() => {
    const found = this.claims();
    return found.length > 1 && found.some((c) => c.total) ? found : [];
  });

  /** The lines on none of several claims, since nothing Breaking B prices from has them, and why. */
  protected readonly onNone = computed(() => {
    const outcome = this.store.priced()?.outcome;
    return this.apart().length > 0 && outcome?.kind === 'priced'
      ? withoutText({
          without: outcome.result.lines
            .filter((l) => l.estimates.length === 0)
            .map((l) => ({ id: l.id, why: whyNoAmount(l) })),
        })
      : '';
  });

  /** Whether more than the amounts is said of several claims: a line on none of them, or without an amount on one. */
  private readonly says = computed(
    () => this.onNone() !== '' || this.apart().some((c) => c.total && withoutText(c.total)),
  );

  /**
   * Whether an amount is missing from several claims. A line Medicare pays nothing for, such as one packaged into
   * another's payment, leaves the total whole.
   */
  protected readonly leavesOut = computed(() => {
    const outcome = this.store.priced()?.outcome;
    const lines = outcome?.kind === 'priced' ? outcome.result.lines : [];
    return (
      this.apart().length > 0 &&
      (this.apart().some((c) => c.total?.without.some((l) => !isSettled(l.why.text))) ||
        lines.some((l) => l.estimates.length === 0 && !isSettled(whyNoAmount(l).text)))
    );
  });

  /** Whether who pays each claim takes more height than a laptop's window has: over two claims, or with more to say of one. */
  protected readonly tall = computed(
    () => this.apart().length > 2 || this.says() || this.apart().some((c) => c.total?.differs),
  );

  /** The allowed amount of each payment system where the claim has no one total, or its range where an answer decides. */
  protected readonly totals = computed(() => {
    const outcome = this.store.priced()?.outcome;
    if (outcome?.kind !== 'priced' || this.claim() || this.apart().length > 0) {
      return [];
    }
    const systems = new Map<string, { value: string; amount: string; partial: boolean }[]>();
    const parts = groups(outcome.result.lines, outcome.result.totals);
    for (const g of parts) {
      const total = g.totals.get('allowed');
      const shown = total && shownValue(total);
      if (total && shown?.status === 'available') {
        const found = systems.get(g.system) ?? [];
        found.push({
          value: shown.value ?? '0',
          amount: amountText(shown),
          partial: partial(total),
        });
        systems.set(g.system, found);
      }
    }
    // The one amount of an estimate with several parts is named: the others could not be priced.
    const named = new Set(parts.map((g) => g.system)).size > 1;
    return [...systems].map(([system, amounts]) => {
      const sorted = [...amounts].sort((a, b) => Number(a.value) - Number(b.value));
      const [low, high] = [sorted[0].amount, sorted[sorted.length - 1].amount];
      return {
        key: system,
        name: named ? systemName(system) : '',
        amount: low === high ? low : `${low} to ${high}`,
        choice: low !== high,
        partial: amounts.some((a) => a.partial),
      };
    });
  });

  /** Newer data came into use after the estimate shown: it stays as it was priced until the person asks (WS-10). */
  protected readonly newer = computed(() => {
    const outcome = this.store.priced()?.outcome;
    const [now, then] = [
      this.watch.bundle(),
      outcome?.kind === 'priced' ? Number(outcome.result.bundleId ?? 0) : 0,
    ];
    return now !== null && then > 0 && now > then;
  });
  /** Files that can change this claim are still loading, so it is not priced yet (ENG-14). */
  protected readonly waiting = computed(() => this.rates.waitsFor() !== '');

  /** Whether the estimate with earlier rates came to an amount, which stands below, not here (ENG-12). */
  private readonly earlier = computed(() => {
    const outcome = this.store.priced()?.outcome;
    const found = outcome?.kind === 'priced' ? outcome.result.provisional : null;
    return groups(found?.lines ?? [], found?.totals ?? []).some((g) => {
      const total = g.totals.get('allowed');
      return !!total && shownValue(total).status === 'available';
    });
  });

  /**
   * What the panel says of a claim without an amount where nothing entered would give it one: a critical access
   * hospital's own services, paid at cost (PS-01), or lines Medicare pays nothing for (RES-04).
   */
  private readonly final = computed(() => {
    const outcome = this.store.priced()?.outcome;
    // A claim's only line without an amount has a reply of its own.
    if (outcome?.kind === 'unpriced') {
      const why = whyUnpriced(outcome.result).text;
      return why === 'Paid at cost' ? finals.cost : isSettled(why) ? finals.nothing : null;
    }
    const lines = outcome?.result.lines ?? [];
    return lines.length === 0
      ? null
      : lines.every(paidAtCost)
        ? finals.cost
        : lines.every(paysNoPart)
          ? finals.nothing
          : lines.every((l) => paidAtCost(l) || paysNoPart(l))
            ? finals.both
            : null;
  });

  /** What the panel names in place of an amount: nothing once priced, or while Medicare's files hold the claim back. */
  protected readonly missing = computed(() =>
    this.store.priced() || this.waiting() ? [] : named(this.todo()),
  );

  /** Whether what Price claim could not do is said by the list, so it is not said twice (a narrow window has no list). */
  protected readonly listed = computed(
    () => this.missing().length > 0 && this.notice() === todoText(this.todo()),
  );

  protected readonly heading = computed(() => {
    if (this.store.priced()) {
      return this.earlier()
        ? 'Estimate with earlier rates'
        : (this.final()?.heading ?? 'No estimate yet');
    }
    if (this.store.worksheet().lines.length === 0) {
      return 'Nothing to price yet';
    }
    if (this.waiting()) {
      return 'Medicare’s prices are loading';
    }
    // Without a modifier, say, a claim is priced as far as it can be; without a ZIP code it is not.
    return this.missing().length === 0
      ? 'Ready to price'
      : this.store.problems().length > 0
        ? 'Not ready to price'
        : 'Almost ready to price';
  });

  protected readonly progress = computed(() => {
    if (this.store.worksheet().lines.length === 0) {
      return 'Add a code to see its Medicare rate.';
    }
    if (this.store.priced()) {
      return this.earlier()
        ? 'As of another date. See below.'
        : (this.final()?.text ?? 'See below for why, and what to do.');
    }
    if (this.waiting()) {
      return 'Some of Medicare’s files for this claim are still loading. A price without them could be wrong, so you can choose Price claim once they are ready.';
    }
    return 'See what Medicare pays and what the patient pays.';
  });
}
