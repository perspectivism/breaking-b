import { NgTemplateOutlet } from '@angular/common';
import { Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { Api, type LoadWhat, type Schemas } from '../api/api';
import { Loads, loadFailure, loadOutcome, loadReason } from '../core/loads';
import { Said } from '../shared/said';
import { Status, type StatusKind } from '../shared/status';

type Item = Schemas['CatalogItem'];

const statuses: Readonly<Partial<Record<string, { text: string; kind: StatusKind }>>> = {
  availableToLoad: { text: 'Available to load', kind: 'muted' },
  awaitingLicense: { text: 'Awaiting license acceptance', kind: 'caution' },
  loading: { text: 'Loading', kind: 'info' },
  needsAdminReview: { text: 'Needs Admin review', kind: 'caution' },
  readyToPrice: { text: 'Ready to price', kind: 'neutral' },
};

// The pipeline stage a loading release has reached, in plain words (ING-06).
const stages: Readonly<Partial<Record<string, string>>> = {
  discovered: 'waiting to download',
  downloaded: 'downloaded',
  parsed: 'read',
  staged: 'ready to publish',
  validated: 'checked',
};

interface Year {
  readonly year: number;
  readonly items: readonly Item[];
  /** What Load year asks for: every release this year still needs, each once. */
  readonly load: readonly string[];
}

interface Dataset {
  readonly dataset: string;
  readonly title: string;
  readonly ready: string;
  readonly years: readonly Year[];
}

/**
 * The Medicare data page (ING-23, EP-17): every release the publishers list for each dataset, by year, with its
 * status and the dates of service ready to price. **Load** and **Load year** ask for the release and the releases it
 * needs to price the same dates, and **Load all of <year>** for every release of the year still to load; the page
 * follows the load and says when it ends.
 */
@Component({
  selector: 'app-medicare-data',
  imports: [NgTemplateOutlet, Status],
  styleUrl: './medicare-data.scss',
  template: `
    <h1>Medicare data</h1>
    <p>
      The CMS releases Breaking B prices from, by dataset and year, and the dates of service each
      dataset is ready to price. Listing reads the publishers' pages and downloads nothing; a load
      runs the same checks as scheduled loading.
    </p>
    @if (years().length > 0) {
      <label for="data-year">Year</label>
      <select id="data-year" (change)="chosenYear.set(+$any($event.target).value)">
        @for (y of years(); track y) {
          <option [value]="y" [selected]="y === year()">{{ y }}</option>
        }
      </select>
      @if (yearLoad().length > 0) {
        <button
          type="button"
          class="primary"
          [attr.aria-disabled]="busy()"
          aria-describedby="load-all-hint"
          (click)="load({ year: year() }, 'All of ' + year(), 'all')"
        >
          Load all of {{ year() }}
        </button>
        <p class="hint" id="load-all-hint">
          Loads every {{ year() }} release not loaded yet, for every payment system, with the files
          each needs, in one step.
        </p>
      }
      <ng-container *ngTemplateOutlet="feedback; context: { $implicit: 'all' }" />
    }
    <!-- What a load is doing, beside the button that asked for it: its sentence, a bar while it runs, and what
         was not loaded. -->
    <ng-template #feedback let-place>
      <p class="notice" role="status">{{ said.at(place) }}</p>
      @if (loadAt() === place) {
        @if (busy()) {
          <progress
            [attr.value]="progress()?.total ? progress()?.done : null"
            [max]="progress()?.total || 1"
            aria-label="Releases loaded"
          ></progress>
        }
        @if (refused().length > 0) {
          <ul class="refused" aria-label="Not loaded">
            @for (r of refused(); track r.releaseId) {
              <li>{{ name(r.releaseId) }}: {{ reason(r) }}</li>
            }
          </ul>
        }
      }
    </ng-template>
    @if (failed()) {
      <p role="alert">
        <app-status kind="critical">The Medicare data list could not be read.</app-status>
        <button type="button" (click)="read()">Try again</button>
      </p>
    } @else if (datasets() === null) {
      <p class="hint">Reading the list…</p>
    } @else if (datasets()?.length === 0) {
      <p class="hint">No releases are listed yet.</p>
    }
    @for (d of datasets(); track d.dataset) {
      <section [attr.aria-labelledby]="'data-' + d.dataset">
        <h2 [id]="'data-' + d.dataset">{{ d.title }}</h2>
        <p>Ready to price: {{ d.ready }}</p>
        @if (shownYears(d).length === 0) {
          <p class="hint">Nothing listed for {{ year() }}.</p>
        }
        @for (y of shownYears(d); track y.year) {
          <div class="year">
            <h3>{{ y.year }}</h3>
            @if (y.load.length > 0) {
              <button
                type="button"
                [attr.aria-label]="'Load year ' + y.year + ', ' + d.title"
                [attr.aria-disabled]="busy()"
                (click)="load(y.load, d.title + ' ' + y.year, d.dataset + y.year)"
              >
                Load year
              </button>
            }
            <ng-container
              *ngTemplateOutlet="feedback; context: { $implicit: d.dataset + y.year }"
            />
          </div>
          <div
            class="scroll"
            tabindex="0"
            role="region"
            [attr.aria-label]="d.title + ', ' + y.year"
          >
            <table>
              <caption class="visually-hidden">
                {{
                  d.title
                }},
                {{
                  y.year
                }}
              </caption>
              <thead>
                <tr>
                  <th scope="col">Release</th>
                  <th scope="col">Dates of service</th>
                  <th scope="col">Published</th>
                  <th scope="col">Status</th>
                  <th scope="col"><span class="visually-hidden">Action</span></th>
                </tr>
              </thead>
              <tbody>
                @for (r of y.items; track r.releaseId) {
                  <tr>
                    <th scope="row">
                      {{ r.name }}
                      @if (revised(r)) {
                        <span class="hint">revision {{ r.revision }}</span>
                      }
                    </th>
                    <td>{{ dates(r) }}</td>
                    <td>{{ r.publishedOn ?? '' }}</td>
                    <td>
                      <app-status [kind]="kind(r.status)">{{ statusText(r.status) }}</app-status>
                      {{ detail(r) }}
                    </td>
                    <td>
                      @if (r.load.length > 0) {
                        <button
                          type="button"
                          [attr.aria-label]="'Load ' + r.name"
                          [attr.aria-disabled]="busy()"
                          (click)="load(r.load, r.name, r.releaseId)"
                        >
                          Load
                        </button>
                      }
                      <ng-container
                        *ngTemplateOutlet="feedback; context: { $implicit: r.releaseId }"
                      />
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>
    }
  `,
})
export class MedicareData {
  private readonly api = inject(Api);
  private readonly loads = inject(Loads);
  private readonly catalog = signal<Schemas['CatalogResponse'] | null>(null);
  private stopped = false;

  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  /** Each load's message, beside the button that asked for it. */
  protected readonly said = new Said();
  /** Where the last load was asked for, and how many of its releases are done. */
  protected readonly loadAt = signal('');
  protected readonly progress = signal<{ readonly done: number; readonly total: number } | null>(
    null,
  );
  protected readonly refused = signal<readonly Schemas['LoadedRelease'][]>([]);
  protected readonly reason = loadReason;
  protected readonly chosenYear = signal<number | null>(null);

  /** Every year listed, newest first. */
  protected readonly years = computed(() =>
    [...new Set((this.catalog()?.items ?? []).map((i) => Number(i.year)))].sort((a, b) => b - a),
  );

  /** What Load all asks for in the year shown: every release still to load, each once (ING-23, ADR 0045). */
  protected readonly yearLoad = computed(
    () => this.catalog()?.years.find((y) => Number(y.year) === this.year())?.load ?? [],
  );

  /** The year shown: the one chosen, else this year if listed, else the newest. */
  protected readonly year = computed(() => {
    const years = this.years();
    const now = new Date().getFullYear();
    return this.chosenYear() ?? (years.includes(now) ? now : (years.at(0) ?? now));
  });

  protected readonly datasets = computed((): Dataset[] | null => {
    const catalog = this.catalog();
    if (!catalog) {
      return null;
    }
    const byDataset = new Map<string, Item[]>();
    for (const item of catalog.items) {
      byDataset.set(item.dataset, [...(byDataset.get(item.dataset) ?? []), item]);
    }
    return [...byDataset]
      .map(([dataset, items]) => {
        const years = [...new Set(items.map((i) => Number(i.year)))].sort((a, b) => b - a);
        const spans = catalog.ready.filter((s) => s.dataset === dataset);
        return {
          dataset,
          title: items[0].title,
          ready:
            spans.length > 0
              ? spans.map((s) => (s.from === s.to ? s.from : `${s.from} to ${s.to}`)).join(', ')
              : 'no dates yet',
          years: years.map((year) => {
            const inYear = items.filter((i) => Number(i.year) === year);
            return { year, items: inYear, load: [...new Set(inYear.flatMap((i) => i.load))] };
          }),
        };
      })
      .sort((a, b) => a.title.localeCompare(b.title));
  });

  /** The end of the load asked for here, which its own follower says. */
  private own: Schemas['LoadStatusBody'] | null = null;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.stopped = true;
    });
    // A load asked for before this page was opened again, or on the worksheet, ends: say so and read the list again.
    const before = this.loads.ended();
    effect(() => {
      const end = this.loads.ended();
      if (end && end !== before && end !== this.own) {
        untracked(() => {
          if (!this.busy()) {
            this.loadAt.set('');
            this.said.set('all', loadOutcome(end));
          }
          this.read();
        });
      }
    });
    this.read();
  }

  protected read(): void {
    this.failed.set(false);
    this.api.catalog().subscribe({
      next: (catalog) => {
        this.catalog.set(catalog);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  protected async load(releases: LoadWhat, what: string, place: string): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    this.refused.set([]);
    this.loadAt.set(place);
    this.progress.set(null);
    this.said.set(place, `Asking to load ${what}…`);
    try {
      const end = await this.loads.follow(
        releases,
        (status) => {
          this.said.set(place, `${what}: ${loadOutcome(status)}`);
          this.progress.set({
            done: status.releases.filter((r) => r.status !== 'loading').length,
            total: status.releases.length,
          });
          this.refused.set(
            status.releases.filter((r) => r.status === 'refused' || r.status === 'failed'),
          );
          this.read();
        },
        () => this.stopped,
      );
      this.own = end;
      this.said.set(place, `${what}: ${loadOutcome(end)}`);
    } catch (error) {
      this.said.set(place, loadFailure(error));
      this.read();
    } finally {
      this.busy.set(false);
    }
  }

  protected shownYears(dataset: Dataset): readonly Year[] {
    return dataset.years.filter((y) => y.year === this.year());
  }

  protected kind(status: string): StatusKind {
    return statuses[status]?.kind ?? 'muted';
  }

  protected statusText(status: string): string {
    return statuses[status]?.text ?? status;
  }

  protected detail(item: Item): string {
    if (item.status === 'loading' && item.stage) {
      return stages[item.stage] ?? item.stage;
    }
    return item.reason ?? '';
  }

  protected revised(item: Item): boolean {
    return Number(item.revision) > 1;
  }

  protected dates(item: Item): string {
    return item.from && item.to ? `${item.from} to ${item.to}` : 'Known once loaded';
  }

  protected name(releaseId: string): string {
    return this.catalog()?.items.find((i) => i.releaseId === releaseId)?.name ?? 'A release';
  }
}
