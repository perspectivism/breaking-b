import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, DOCUMENT, inject, input, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { bringIntoView } from '../shared/bring-into-view';
import { type Claim, claimLines, type ClaimLine, spanText, systemName } from './view';

/** How many lines show before the rest are asked for; paper has them all. */
const first = 10;

/**
 * A claim line by line, as a remittance lists it: what each is priced from, what Medicare allows for it, and their total,
 * before the same amounts by fee schedule. A code leads to its line's details (PS-04, RES-06).
 */
@Component({
  selector: 'app-claim-lines',
  imports: [NgTemplateOutlet],
  styleUrl: './claim-lines.scss',
  template: `
    <h3 [id]="id() + '-heading'">{{ claim().name || 'The claim' }}, line by line</h3>
    <p class="hint screen-only">Select a code to see its details.</p>
    <table [id]="id()" [attr.aria-labelledby]="id() + '-heading'">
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
              } @else {
                <span class="none">{{ row.system ? 'No amount' : 'No estimate' }}</span>
              }
            </td>
          </tr>
        }
      </tbody>
      @if (claim().total; as total) {
        <tfoot>
          <tr>
            <th scope="row" colspan="2">
              {{
                rows().length > first ? 'Total of all ' + claim().lines.length + ' lines' : 'Total'
              }}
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
      @for (part of spanText(span).split(' to '); track $index) {
        {{ $first ? '' : ' ' }}<span class="part-of">{{ $first ? '' : 'to ' }}{{ part }}</span>
      }
    </ng-template>
    @if (rows().length > first) {
      <button
        type="button"
        class="more"
        [attr.aria-expanded]="all()"
        [attr.aria-controls]="id()"
        (click)="all.set(!all())"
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

  protected readonly first = first;
  protected readonly all = signal(false);
  protected readonly spanText = spanText;
  protected readonly systemName = systemName;
  protected readonly id = computed(() => `${this.prefix()}${this.claim().key}claim-lines`);
  protected readonly rows = computed(() => claimLines(this.claim(), this.lines()));
  private readonly document = inject(DOCUMENT);

  /** Moves focus to the line's own amounts and math, or to why it has none. */
  protected show(row: ClaimLine): void {
    const at = row.system ? `line-${row.line}-${row.group}-heading` : `unpriced-${row.line}`;
    bringIntoView(this.document.getElementById(this.prefix() + at), 'start');
  }
}
