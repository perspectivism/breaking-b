import { Component, input, model } from '@angular/core';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { nextUtcDay, when } from '../shared/when';

type Ai = Schemas['AiSettings'];
type Limit =
  | 'maxOutputTokens'
  | 'batchRequests'
  | 'dailyRequests'
  | 'batchSearches'
  | 'dailySearches'
  | 'codeFindingDays'
  | 'descriptionFindingDays'
  | 'rateFindingDays'
  | 'priceFindingDays';

/** A number an Admin sets, with the range the server checks. */
interface Setting {
  readonly key: Limit;
  readonly text: string;
  readonly min: number;
  readonly max: number;
  readonly fallback: number;
}

/** The usage limits (ADM-11). */
const limits: readonly Setting[] = [
  {
    key: 'maxOutputTokens',
    text: 'Most output tokens one AI answer may use (100 to 16,000)',
    min: 100,
    max: 16000,
    fallback: 1500,
  },
  {
    key: 'batchRequests',
    text: 'Web lookup requests one batch may send (1 to 500)',
    min: 1,
    max: 500,
    fallback: 20,
  },
  {
    key: 'dailyRequests',
    text: 'Web lookup requests a day, for everyone (1 to 100,000)',
    min: 1,
    max: 100000,
    fallback: 100,
  },
  {
    key: 'batchSearches',
    text: 'Billable searches after which a batch stops starting requests',
    min: 1,
    max: 1000000,
    fallback: 60,
  },
  {
    key: 'dailySearches',
    text: 'Billable searches after which no more lookups start that day',
    min: 1,
    max: 1000000,
    fallback: 300,
  },
];

/** How long web findings are kept, by kind (AI-16). */
const kept: readonly Setting[] = [
  {
    key: 'codeFindingDays',
    text: 'Codes found, in days (1 to 365)',
    min: 1,
    max: 365,
    fallback: 90,
  },
  {
    key: 'descriptionFindingDays',
    text: 'Descriptions found, in days (1 to 365)',
    min: 1,
    max: 365,
    fallback: 90,
  },
  {
    key: 'rateFindingDays',
    text: 'Medicare rates found, in days (1 to 365)',
    min: 1,
    max: 365,
    fallback: 30,
  },
  {
    key: 'priceFindingDays',
    text: 'Provider prices found, in days (1 to 365)',
    min: 1,
    max: 365,
    fallback: 30,
  },
];

/**
 * The AI section of first-run setup and Settings (ADM-10, ADM-11, AI-04): AI on or off; web lookup, only with the
 * search backend's terms shown and confirmed here; the usage limits; how long web findings are kept; and the application identities that may run
 * paid lookups (IAM-02).
 */
@Component({
  selector: 'app-ai-settings',
  imports: [Status],
  styleUrl: './admin.scss',
  styles: `
    .terms a {
      overflow-wrap: anywhere;
    }
  `,
  template: `
    @let a = value();
    @if (!connected()) {
      <p>
        <app-status kind="info"
          >No Foundry resource is connected, so AI features stay off.</app-status
        >
      </p>
    }
    <div class="check">
      <input
        [id]="prefix() + '-enabled'"
        type="checkbox"
        [disabled]="!connected()"
        [checked]="a.enabled === true"
        (change)="setEnabled($any($event.target).checked)"
      />
      <label [for]="prefix() + '-enabled'">
        AI features on: answers about a price, plain-language explanations, search by meaning and
        help with data changes
      </label>
    </div>
    <div class="check">
      <input
        [id]="prefix() + '-web'"
        type="checkbox"
        [disabled]="a.enabled !== true"
        [checked]="a.webLookup === true"
        (change)="setWebLookup($any($event.target).checked)"
      />
      <label [for]="prefix() + '-web'"
        >Web lookup of missing codes and published rates (paid)</label
      >
    </div>
    <section class="terms" [attr.aria-labelledby]="prefix() + '-terms'">
      <h3 [id]="prefix() + '-terms'">Web lookup terms: {{ terms().backend }}</h3>
      <p>{{ terms().text }}</p>
      <ul>
        @for (link of terms().links; track link) {
          <li>
            <a [href]="link" target="_blank" rel="noopener noreferrer">{{ link }}</a>
          </li>
        }
      </ul>
      @if (a.webLookup && a.webLookupTerms !== terms().id) {
        <p>
          <app-status kind="caution"
            >These terms changed since web lookup was turned on, so it is off until you save
            again.</app-status
          >
        </p>
      }
      <p class="hint">
        Turning web lookup on and saving confirms you have read these terms for this instance.
      </p>
    </section>
    <h3>Usage limits</h3>
    @for (l of limits; track l.key) {
      <div class="field">
        <label [for]="prefix() + '-' + l.key">{{ l.text }}</label>
        <input
          [id]="prefix() + '-' + l.key"
          type="number"
          [min]="l.min"
          [max]="l.max"
          [value]="a[l.key] ?? l.fallback"
          (input)="setLimit(l.key, +$any($event.target).value)"
        />
      </div>
    }
    <p class="hint">
      Billable-search thresholds are soft: requests already sent can pass them. The daily limits
      reset at 00:00 Coordinated Universal Time (UTC); the next reset is {{ reset }}.
    </p>
    <h3>How long web findings are kept</h3>
    @for (l of kept; track l.key) {
      <div class="field">
        <label [for]="prefix() + '-' + l.key">{{ l.text }}</label>
        <input
          [id]="prefix() + '-' + l.key"
          type="number"
          [min]="l.min"
          [max]="l.max"
          [value]="a[l.key] ?? l.fallback"
          (input)="setLimit(l.key, +$any($event.target).value)"
        />
      </div>
    }
    <p class="hint">
      A change applies to findings saved from then on. A finding from a site whose terms Breaking B
      has not recorded, such as a Medicare contractor's, lasts 24 hours.
    </p>
    <div class="field">
      <label [for]="prefix() + '-apps'">
        Application identities that may run paid web lookups: object IDs, one a line
      </label>
      <textarea
        [id]="prefix() + '-apps'"
        rows="3"
        [value]="(a.lookupApplications ?? []).join('\\n')"
        (change)="set({ lookupApplications: lines($any($event.target).value) })"
      ></textarea>
    </div>
  `,
})
export class AiSettingsForm {
  readonly value = model.required<Ai>();
  readonly terms = input.required<Schemas['WebLookupTermsBody']>();
  readonly connected = input(true);
  /** Makes the element IDs unique where two forms could share a page. */
  readonly prefix = input('ai');
  protected readonly limits = limits;
  protected readonly kept = kept;
  /** The next daily reset, in the Admin's time zone (ADM-11); read on each render, so an open page never shows a past one. */
  protected get reset(): string {
    return when(nextUtcDay(new Date()));
  }

  protected set(change: Partial<Ai>): void {
    this.value.set({ ...this.value(), ...change });
  }

  /** Web lookup needs AI on, so turning AI off turns it off too. */
  protected setEnabled(on: boolean): void {
    this.set(on ? { enabled: true } : { enabled: false, webLookup: false, webLookupTerms: null });
  }

  protected setLimit(key: Limit, value: number): void {
    this.set({ [key]: value });
  }

  /** Web lookup goes on only with the terms shown above (AI-04). */
  protected setWebLookup(on: boolean): void {
    this.set({ webLookup: on, webLookupTerms: on ? this.terms().id : null });
  }

  protected lines(text: string): string[] {
    return text
      .split('\n')
      .map((l) => l.trim())
      .filter((l) => l.length > 0);
  }
}
