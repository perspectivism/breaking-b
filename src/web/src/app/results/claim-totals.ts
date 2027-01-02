import { Component, computed, input } from '@angular/core';
import { KeepsHeight } from '../shared/keeps-height';
import {
  type Claim,
  claimPaysNothing,
  claimsText,
  type ClaimTotal,
  type Span,
  spanParts,
  spanText,
  totalMeans,
  withoutText,
} from './view';

/** What each claim of an estimate comes to and who pays it, above everything else in the estimate (WS-09, PS-04). */
@Component({
  selector: 'app-claim-totals',
  imports: [KeepsHeight],
  styleUrl: './claim-totals.scss',
  template: `
    <div [class.claims]="apart()">
      @for (claim of claims(); track claim.key) {
        @if (claim.total || claim.why || apart()) {
          <section
            class="claim"
            [attr.aria-labelledby]="prefix() + claim.key + 'claim-total'"
            [appKeepsHeight]="keeps() ? codesOf(claim) : null"
          >
            <div class="what">
              <h3 [id]="prefix() + claim.key + 'claim-total'">
                {{ claim.name || 'Estimated total' }}
              </h3>
              @if (claim.total; as c) {
                <p
                  class="sum"
                  [style.--chars]="spanText(c.allowed).length"
                  [style.--longest]="longestPart(c.allowed)"
                >
                  @for (part of spanParts(c.allowed); track $index) {
                    {{ $first ? '' : ' ' }}<span>{{ part }}</span>
                  }
                </p>
                <p class="hint">{{ totalMeans(c) }}</p>
                @if (without(claim); as text) {
                  <p class="hint">{{ text }}</p>
                }
              } @else {
                <p class="hint">
                  @if (claim.why) {
                    {{ claim.why }} Each amount is below.
                  } @else if (claimPaysNothing(claim)) {
                    Medicare pays nothing for this claim. The reasons are below.
                  } @else {
                    No total yet. The reason is below.
                  }
                </p>
              }
              <!-- Under the amount, so that those of claims beside each other are in one line. -->
              @if (claim.from) {
                <p class="hint">{{ claim.from }}</p>
              }
            </div>
            @if (claim.total; as c) {
              @if (c.split.length > 0 || keeps()) {
                <div class="shares">
                  <dl [style.--most]="mostChars(c)">
                    @for (name of c.names; track name) {
                      <div>
                        <dt>{{ name }}</dt>
                        @if (share(c, name); as part) {
                          <dd [style.--chars]="spanText(part).length">{{ spanText(part) }}</dd>
                        } @else {
                          <dd>
                            <span aria-hidden="true">—</span>
                            <span class="visually-hidden">not known yet</span>
                          </dd>
                        }
                      </div>
                    }
                  </dl>
                  @if (keeps() || toNarrow(c) || hint(c)) {
                    <!-- With the question on the page, the card is as high before an answer as after it (RES-06). -->
                    <div class="slot">
                      @if (keeps()) {
                        @for (text of answers; track text) {
                          <p class="hint room" aria-hidden="true">
                            <strong class="answer">{{ text }}</strong> {{ c.mayDiffer }}
                          </p>
                        }
                      }
                      <p class="hint">
                        @if (toNarrow(c); as text) {
                          <strong class="answer">{{ text }}</strong>
                        }
                        {{ hint(c) }}
                      </p>
                    </div>
                  }
                </div>
              } @else {
                <p class="hint">
                  What Medicare and the patient each pay is not certain yet. The reason is below.
                </p>
              }
            }
          </section>
        }
      }
    </div>
    @if (apart()) {
      <p class="separately">{{ claimsText(claims()) }}</p>
    }
  `,
})
export class ClaimTotals {
  readonly claims = input.required<readonly Claim[]>();
  /** Prefixes IDs, so two sets can share the page. */
  readonly prefix = input.required<string>();
  /** Whether the estimate already names the lines left out of its one claim. */
  readonly said = input(false);

  /** Whether “Which one applies?” is on the page, answered or not. */
  readonly keeps = input(false);

  /** Whether “Which one applies?” is still open: another claim's answer can decide what this one's patient pays. */
  readonly asks = input(false);

  protected readonly apart = computed(() => this.claims().length > 1);
  protected readonly spanText = spanText;
  protected readonly spanParts = spanParts;
  protected readonly longestPart = (span: Span) =>
    Math.max(...spanParts(span).map((part) => part.length));
  protected readonly claimsText = claimsText;
  protected readonly claimPaysNothing = claimPaysNothing;
  protected readonly totalMeans = totalMeans;

  private readonly onDeductible = 'Fill in “Part B deductible” above to narrow it.';
  private readonly onAnswer = 'Answer “Which one applies?” below to narrow it.';
  /** What the card can ask for, whose room is kept whichever it asks. */
  protected readonly answers = [this.onAnswer, this.onDeductible];

  /** The characters of the longest amount: where it has no room beside its name, every amount is under its own. */
  protected mostChars(total: ClaimTotal): number {
    return Math.max(0, ...total.split.map((part) => spanText(part).length));
  }

  protected share(total: ClaimTotal, name: string): Span | undefined {
    return total.split.find((part) => part.name === name);
  }

  /** The lines a claim's card is about: with others it takes its own height again. */
  protected codesOf(claim: Claim): string {
    return claim.groups
      .flatMap((g) => g.entries.map(({ line }) => `${line.id} ${line.input.code ?? ''}`))
      .join();
  }

  /** What to do about a range, or about who pays not being known yet: the question first. Empty where nothing entered changes it. */
  protected toNarrow(total: ClaimTotal): string {
    return total.split.length > 0
      ? total.narrows
        ? this.onAnswer
        : total.deductible
          ? this.onDeductible
          : ''
      : total.choice || this.asks()
        ? 'Answer “Which one applies?” below to see what each pays.'
        : '';
  }

  /** Why the shares do not add up to what Medicare allows, or are not known yet; empty where there is nothing to say. */
  protected hint(total: ClaimTotal): string {
    return total.split.length > 0
      ? total.differs
      : this.toNarrow(total)
        ? ''
        : 'Not certain yet. The reason is below.';
  }

  protected without(claim: Claim): string {
    return claim.total && !(this.said() && !this.apart()) ? withoutText(claim.total) : '';
  }
}
