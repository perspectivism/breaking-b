import { Component, computed, input } from '@angular/core';
import { cents, dollars } from './view';

/** One span of days and its amount; null is a gap, where no comparable estimate exists. */
export interface Span {
  readonly from: string;
  readonly to: string;
  readonly amount: string | null;
}

interface Drawn {
  readonly x: number;
  readonly width: number;
  readonly y: number | null;
}

const width = 600;
const height = 160;
const day = 86_400_000;

/**
 * The history step chart for a date range (DSN-08, EXP-07): one amount over time, with gaps shaded. Geometry is
 * SVG attributes and the labels are HTML, so it stays readable at 320 px and needs no style the CSP refuses
 * (ADR 0024). The same numbers are in the table beside it.
 */
@Component({
  selector: 'app-step-chart',
  styleUrl: './step-chart.scss',
  template: `
    <figure>
      <figcaption>{{ label() }}</figcaption>
      <div class="plot">
        <div class="y" aria-hidden="true">
          <span>{{ top() }}</span>
          <span>$0.00</span>
        </div>
        <svg
          [attr.viewBox]="'0 0 ' + width + ' ' + height"
          preserveAspectRatio="none"
          role="img"
          [attr.aria-label]="summary()"
        >
          @for (s of drawn(); track $index) {
            @if (s.y === null) {
              <rect
                class="gap"
                [attr.x]="s.x"
                y="0"
                [attr.width]="s.width"
                [attr.height]="height"
              />
            } @else {
              <line
                class="step"
                [attr.x1]="s.x"
                [attr.x2]="s.x + s.width"
                [attr.y1]="s.y"
                [attr.y2]="s.y"
                vector-effect="non-scaling-stroke"
              />
              @if ($index > 0 && drawn()[$index - 1].y !== null) {
                <line
                  class="rise"
                  [attr.x1]="s.x"
                  [attr.x2]="s.x"
                  [attr.y1]="drawn()[$index - 1].y"
                  [attr.y2]="s.y"
                  vector-effect="non-scaling-stroke"
                />
              }
            }
          }
          <line
            class="axis"
            x1="0"
            [attr.x2]="width"
            [attr.y1]="height"
            [attr.y2]="height"
            vector-effect="non-scaling-stroke"
          />
        </svg>
      </div>
      <div class="x" aria-hidden="true">
        <span>{{ spans()[0]?.from }}</span>
        <span>{{ spans().at(-1)?.to }}</span>
      </div>
      @if (hasGap()) {
        <p class="key"><span class="swatch" aria-hidden="true"></span> No comparable estimate</p>
      }
    </figure>
  `,
})
export class StepChart {
  readonly spans = input.required<readonly Span[]>();
  readonly label = input.required<string>();

  protected readonly width = width;
  protected readonly height = height;

  private readonly most = computed(() =>
    this.spans().reduce((m, s) => {
      const c = cents(s.amount);
      return c !== null && c > m ? c : m;
    }, 0n),
  );

  protected readonly top = computed(() => dollars(format(this.most())));
  protected readonly hasGap = computed(() => this.spans().some((s) => s.amount === null));

  protected readonly drawn = computed<Drawn[]>(() => {
    const spans = this.spans();
    if (spans.length === 0) {
      return [];
    }
    const start = time(spans[0].from);
    const end = time(spans[spans.length - 1].to) + day;
    const scale = width / Math.max(end - start, day);
    const most = Number(this.most());
    return spans.map((s) => {
      const c = cents(s.amount);
      const x = (time(s.from) - start) * scale;
      return {
        x,
        width: (time(s.to) + day - time(s.from)) * scale,
        // A little room above the highest amount, so its line is not on the edge.
        y: c === null ? null : most === 0 ? height : height - (Number(c) / most) * height * 0.9,
      };
    });
  });

  protected readonly summary = computed(() => {
    const spans = this.spans();
    const parts = spans.map(
      (s) => `${s.from} to ${s.to}: ${s.amount === null ? 'no estimate' : dollars(s.amount)}`,
    );
    return `${this.label()}. ${parts.join('; ')}.`;
  });
}

function time(date: string): number {
  return Date.parse(`${date}T00:00:00Z`);
}

function format(amount: bigint): string {
  return `${String(amount / 100n)}.${String(amount % 100n).padStart(2, '0')}`;
}
