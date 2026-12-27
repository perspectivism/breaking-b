import { NgTemplateOutlet } from '@angular/common';
import {
  afterNextRender,
  Component,
  computed,
  DOCUMENT,
  inject,
  Injector,
  input,
  linkedSignal,
  signal,
} from '@angular/core';
import type { Schemas } from '../api/api';
import { bringIntoView } from '../shared/bring-into-view';
import { Status } from '../shared/status';
import {
  type Claim,
  claimLines,
  type ClaimLine,
  inTwo,
  spanParts,
  spanText,
  systemName,
} from './view';

/** How many lines show before the rest are asked for; paper has them all. */
const first = 10;

/** Characters of the longest amount or range, of the longest single amount and of the longest half of a range. */
interface Widths {
  readonly whole: number;
  readonly one: number;
  readonly part: number;
  /** Whether a line has words with a mark instead, which need more room on a phone than an amount. */
  readonly words: boolean;
}

/**
 * A claim line by line, as a remittance lists it: what each is priced from, what Medicare allows for it, and their total,
 * before the same amounts by fee schedule. A code leads to its line's details (PS-04, RES-06).
 */
@Component({
  selector: 'app-claim-lines',
  imports: [NgTemplateOutlet, Status],
  styleUrl: './claim-lines.scss',
  template: `
    <h3 [id]="id() + '-heading'">{{ claim().name || 'The claim' }}, line by line</h3>
    <p class="hint screen-only">Select a code to see its details.</p>
    <table [id]="id()" [attr.aria-labelledby]="id() + '-heading'">
      <colgroup>
        <col class="number" />
        <col class="codes" />
        <col class="from" />
        <col
          class="allows"
          [class.words]="digits().words"
          [style.--whole]="digits().whole"
          [style.--one]="digits().one"
          [style.--part]="digits().part"
        />
      </colgroup>
      <thead>
        <tr>
          <th scope="col">Line</th>
          <th scope="col">Code</th>
          <th scope="col" class="from">Priced from</th>
          <th scope="col" class="amount">Medicare allows</th>
        </tr>
      </thead>
      <tbody>
        @for (row of rows(); track row.key) {
          <tr [class.rest]="!all() && $index >= first">
            <th scope="row">{{ row.line }}</th>
            <td>
              <button type="button" class="link to-line" (click)="show(row)">
                {{ row.code }} <span class="visually-hidden">details of line {{ row.line }}</span>
              </button>
              @for (m of row.modifiers; track $index) {
                {{ ' ' }}<span class="code">{{ m }}</span>
              }
              @if (row.part) {
                <span class="part">{{ row.part }}</span>
              }
              <!-- On a phone, where that column has no room, under the code. -->
              @if (row.system) {
                <span class="under">{{ systemName(row.system) }}</span>
              }
            </td>
            <td class="from">{{ row.system ? systemName(row.system) : '' }}</td>
            <td class="amount">
              @if (row.allowed; as allowed) {
                <ng-container
                  [ngTemplateOutlet]="amount"
                  [ngTemplateOutletContext]="{ $implicit: allowed }"
                />
              } @else if (row.why?.mark; as mark) {
                <app-status [kind]="mark" class="not" [class.wraps]="mark === 'caution'">{{
                  inTwo(row.why?.text ?? '')
                }}</app-status>
              } @else {
                <span class="none">{{ row.why?.text }}</span>
              }
            </td>
          </tr>
        }
      </tbody>
      @if (claim().total; as total) {
        <tfoot>
          <tr>
            <th scope="row" colspan="2">
              {{ rows().length > first ? totalOf(total.without.length) : 'Total' }}
            </th>
            <td class="from"></td>
            <td class="amount">
              <ng-container
                [ngTemplateOutlet]="amount"
                [ngTemplateOutletContext]="{ $implicit: total.allowed }"
              />
            </td>
          </tr>
        </tfoot>
      }
    </table>
    <!-- A range breaks, if it must, before "to". -->
    <ng-template #amount let-span>
      @for (part of spanParts(span); track $index) {
        {{ $first ? '' : ' ' }}<span class="part-of">{{ part }}</span>
      }
    </ng-template>
    @if (rows().length > first) {
      <button
        type="button"
        class="more"
        [attr.aria-expanded]="all()"
        [attr.aria-controls]="id()"
        (click)="toggle($event)"
      >
        {{ all() ? 'Show the first ' + first : 'Show all ' + rows().length }}
      </button>
    }
  `,
})
export class ClaimLines {
  readonly claim = input.required<Claim>();
  /** Every line of the estimate, for those the claim has no amount for. */
  readonly lines = input.required<readonly Schemas['LineBodyResult'][]>();
  /** Prefixes IDs, so two sets can share the page. */
  readonly prefix = input.required<string>();

  /** Whether “Which one applies?” is on the page, so the columns keep their widths whatever the answer. */
  readonly keeps = input(false);

  protected readonly first = first;
  protected readonly all = signal(false);
  protected readonly spanParts = spanParts;
  protected readonly inTwo = inTwo;
  protected readonly systemName = systemName;
  protected readonly id = computed(() => `${this.prefix()}${this.claim().key}claim-lines`);
  protected readonly rows = computed(() => claimLines(this.claim(), this.lines()));
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);

  /** The characters of the widest amount and range the column can hold, so none leaves it. */
  protected readonly digits = linkedSignal<Widths & { of: string }, Widths>({
    source: () => ({ ...this.widths(), of: this.keeps() ? this.claim().lines.join() : '' }),
    computation: (now, before) =>
      before && now.of !== '' && before.source.of === now.of
        ? {
            whole: Math.max(now.whole, before.value.whole),
            one: Math.max(now.one, before.value.one),
            part: Math.max(now.part, before.value.part),
            words: now.words || before.value.words,
          }
        : now,
  });

  private widths(): Widths {
    const spans = [...this.rows().map((r) => r.allowed), this.claim().total?.allowed ?? null];
    const texts = spans.flatMap((s) => (s ? [spanText(s)] : []));
    const longest = (all: readonly string[]) => Math.max(0, ...all.map((text) => text.length));
    return {
      whole: longest(texts),
      one: longest(texts.filter((text) => !text.includes(' to '))),
      part: longest(
        texts.filter((text) => text.includes(' to ')).flatMap((text) => text.split(/ (?=to )/)),
      ),
      words: this.rows().some((r) => r.why?.mark),
    };
  }

  /** "Total of 12 lines", since not all are in view; the lines with no amount are not in it. */
  protected totalOf(without: number): string {
    const lines = this.claim().lines.length;
    return without > 0
      ? `Total of ${String(lines - without)} of ${String(lines)} lines`
      : `Total of all ${String(lines)} lines`;
  }

  /** Closing the list takes the page's end up with it, so the button is brought back to where it can be seen. */
  protected toggle(event: Event): void {
    this.all.update((all) => !all);
    if (!this.all()) {
      const button = event.currentTarget as HTMLElement;
      afterNextRender(
        () => {
          bringIntoView(button, 'nearest');
        },
        { injector: this.injector },
      );
    }
  }

  /** Moves focus to the line's own amounts and math, or to why it has none. */
  protected show(row: ClaimLine): void {
    const at = row.system ? `line-${row.line}-${row.group}-heading` : `unpriced-${row.line}`;
    bringIntoView(this.document.getElementById(this.prefix() + at), 'start');
  }
}
