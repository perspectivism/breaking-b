import { Component, inject, input, model } from '@angular/core';
import { SignIn } from '../core/sign-in';
import { docsLink } from '../shared/docs';
import { FieldChecks, limitProblem, objectIdsProblem, typed } from '../shared/field-checks';
import { type Limit, settingsLimits } from './settings-limits';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { nextUtcDay, when } from '../shared/when';

type Ai = Schemas['AiSettings'];
type LimitKey =
  | 'maxOutputTokens'
  | 'dailyAnswers'
  | 'batchRequests'
  | 'dailyRequests'
  | 'batchSearches'
  | 'dailySearches'
  | 'codeFindingDays'
  | 'descriptionFindingDays'
  | 'rateFindingDays'
  | 'priceFindingDays';

/** A number an Admin sets, with the limit the server checks (settings-limits.ts). */
interface Setting {
  readonly key: LimitKey;
  readonly text: string;
  readonly limit: keyof typeof settingsLimits;
  readonly fallback: number;
}

/** The usage limits (ADM-11). */
const limits: readonly Setting[] = [
  {
    key: 'maxOutputTokens',
    text: 'Most output tokens one AI answer may use, the model’s reasoning included',
    limit: 'maxOutputTokens',
    fallback: 16000,
  },
  {
    key: 'dailyAnswers',
    text: 'AI requests a day for questions, explanations, file proposals and reading web pages, for everyone',
    limit: 'dailyAnswers',
    fallback: 1000,
  },
  {
    key: 'batchRequests',
    text: 'Web lookup requests one batch may send',
    limit: 'batchRequests',
    fallback: 20,
  },
  {
    key: 'dailyRequests',
    text: 'Web lookup requests a day, for everyone',
    limit: 'dailyRequests',
    fallback: 300,
  },
  {
    key: 'batchSearches',
    text: 'Billable searches after which a batch stops starting requests',
    limit: 'batchSearches',
    fallback: 60,
  },
  {
    key: 'dailySearches',
    text: 'Billable searches after which no more lookups start that day',
    limit: 'dailySearches',
    fallback: 900,
  },
];

/** How long web findings are kept, by kind (AI-16). */
const kept: readonly Setting[] = [
  { key: 'codeFindingDays', text: 'Codes found, in days', limit: 'findingDays', fallback: 90 },
  {
    key: 'descriptionFindingDays',
    text: 'Descriptions found, in days',
    limit: 'findingDays',
    fallback: 90,
  },
  {
    key: 'rateFindingDays',
    text: 'Medicare rates found, in days',
    limit: 'findingDays',
    fallback: 30,
  },
  {
    key: 'priceFindingDays',
    text: 'Provider prices found, in days',
    limit: 'findingDays',
    fallback: 30,
  },
];

/** Where connecting Foundry is explained, for a local instance and for Azure. */
const setupGuide = docsLink('ai-features.md#local-setup');

/** Microsoft's explanation of an application's object ID, the service principal's (Enterprise applications). */
const objectIdGuide =
  'https://learn.microsoft.com/entra/identity-platform/app-objects-and-service-principals';

/** A batch may not be allowed more than a day: the error shows on the batch field. */
const perDay: Readonly<Partial<Record<LimitKey, LimitKey>>> = {
  batchRequests: 'dailyRequests',
  batchSearches: 'dailySearches',
};

/** A label with the range its limit allows, such as "(1 to 500)". */
function labelOf(setting: Setting): string {
  const limit: Limit = settingsLimits[setting.limit];
  const number = (n: number) => n.toLocaleString('en-US');
  return limit.max === undefined
    ? setting.text
    : `${setting.text} (${number(limit.min)} to ${number(limit.max)})`;
}

/**
 * The AI section of first-run setup and Settings (ADM-10, ADM-11, AI-04): AI on or off; web lookup, ticked with AI and
 * only with the search backend's terms shown and confirmed here; the usage limits; how long web findings are kept; and, with Entra
 * sign-in and Foundry connected, the programs that may run paid lookups (IAM-02). Without Foundry it says how to
 * connect it.
 */
@Component({
  selector: 'app-ai-settings',
  imports: [Status],
  styleUrl: './admin.scss',
  styles: `
    .terms a {
      overflow-wrap: anywhere;
    }

    /* The first thing on the form while Foundry is not connected, so it is not missed. */
    .off {
      margin-block-end: var(--space-4);
      padding: var(--space-3) var(--space-4);
      border: 1px solid var(--color-line);
      border-inline-start: 4px solid var(--color-info);
      border-radius: var(--radius-control);
      background: var(--color-highlight);
    }

    .off p {
      margin: var(--space-2) 0 0;
    }

    .off p:first-child {
      margin-top: 0;
    }
  `,
  template: `
    @let a = value();
    @if (!connected()) {
      <div class="off" role="note" [attr.aria-labelledby]="prefix() + '-off'">
        <p [id]="prefix() + '-off'">
          <app-status kind="info"
            >No Foundry resource is connected, so AI features stay off.</app-status
          >
        </p>
        <p>
          AI is optional: pricing, search, bulk jobs and every other screen work without it. To
          connect your own Microsoft Foundry resource, run <code>scripts/ai-setup.sh</code> on a
          local instance, or deploy to Azure with <code>--ai on</code>; then turn AI on here.
        </p>
        <p>
          <a [href]="setupGuide" target="_blank" rel="noopener noreferrer"
            >How to connect Foundry</a
          >
        </p>
      </div>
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
    <!-- Each use of CPT codes the page asks about, under what it belongs to. -->
    <ng-content select="[cptWithAi]" />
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
    <p class="hint">
      Breaking B shows each lookup of a code or rate and asks before sending it. Two are sent at
      once: a question in <strong>Ask about this price</strong> that nothing here answers, and a
      code in <strong>Explain … in plain language</strong> that only a shortened description is
      loaded for. Microsoft charges for each search.
    </p>
    <ng-content select="[cptInWebLookup]" />
    <section class="terms" [attr.aria-labelledby]="prefix() + '-terms'">
      <h3 [id]="prefix() + '-terms'">Web lookup terms: {{ terms().backend }}</h3>
      <p>{{ terms().text }}</p>
      <ul class="links">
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
    @if (!connected()) {
      <p class="hint">These apply once Foundry is connected and AI is on.</p>
    }
    @for (l of limits; track l.key) {
      <div class="field">
        <label [for]="prefix() + '-' + l.key">{{ label(l) }}</label>
        <input
          [id]="prefix() + '-' + l.key"
          type="number"
          inputmode="numeric"
          [value]="a[l.key] ?? l.fallback"
          [attr.aria-invalid]="checks.error(prefix() + '-' + l.key) ? true : null"
          [attr.aria-describedby]="checks.describedBy(prefix() + '-' + l.key)"
          (input)="setLimit(l.key, $any($event.target).value)"
          (blur)="checks.leave(prefix() + '-' + l.key)"
        />
        @if (checks.error(prefix() + '-' + l.key); as message) {
          <p class="error" [id]="prefix() + '-' + l.key + '-error'">{{ message }}</p>
        }
      </div>
    }
    <p class="hint">
      Billable-search thresholds are soft: requests already sent can pass them. The daily limits
      reset at 00:00 Coordinated Universal Time (UTC); the next reset is {{ reset }}.
    </p>
    <h3>How long web findings are kept</h3>
    @for (l of kept; track l.key) {
      <div class="field">
        <label [for]="prefix() + '-' + l.key">{{ label(l) }}</label>
        <input
          [id]="prefix() + '-' + l.key"
          type="number"
          inputmode="numeric"
          [value]="a[l.key] ?? l.fallback"
          [attr.aria-invalid]="checks.error(prefix() + '-' + l.key) ? true : null"
          [attr.aria-describedby]="checks.describedBy(prefix() + '-' + l.key)"
          (input)="setLimit(l.key, $any($event.target).value)"
          (blur)="checks.leave(prefix() + '-' + l.key)"
        />
        @if (checks.error(prefix() + '-' + l.key); as message) {
          <p class="error" [id]="prefix() + '-' + l.key + '-error'">{{ message }}</p>
        }
      </div>
    }
    <p class="hint">
      A change applies to findings saved from then on. A finding from a site whose terms Breaking B
      has not recorded, such as a Medicare contractor's, lasts 24 hours.
    </p>
    @if ((connected() && entra) || (a.lookupApplications ?? []).length > 0) {
      <div class="field">
        <label [for]="prefix() + '-apps'">
          Programs that may run paid web lookups: object IDs, one a line
        </label>
        <p class="hint" [id]="prefix() + '-apps-hint'">
          A program that calls the REST API or MCP server with its own Entra identity may run paid
          web lookups only if it is listed here. Use the Object ID shown for it under Enterprise
          applications in the Microsoft Entra admin center, not its Application (client) ID. Empty:
          no program may.
          <a [href]="objectIdGuide" target="_blank" rel="noopener noreferrer"
            >Application and service principal objects</a
          >
        </p>
        <textarea
          [id]="prefix() + '-apps'"
          rows="3"
          [value]="(a.lookupApplications ?? []).join('\\n')"
          [attr.aria-invalid]="checks.error(prefix() + '-apps') ? true : null"
          [attr.aria-describedby]="checks.describedBy(prefix() + '-apps', prefix() + '-apps-hint')"
          (input)="checks.typed(prefix() + '-apps')"
          (change)="set({ lookupApplications: lines($any($event.target).value) })"
          (blur)="checks.leave(prefix() + '-apps')"
        ></textarea>
        @if (checks.error(prefix() + '-apps'); as message) {
          <p class="error" [id]="prefix() + '-apps-error'">{{ message }}</p>
        }
      </div>
    }
  `,
})
export class AiSettingsForm {
  readonly value = model.required<Ai>();
  readonly terms = input.required<Schemas['WebLookupTermsBody']>();
  readonly connected = input(true);
  /** Makes the element IDs unique where two forms could share a page. */
  readonly prefix = input('ai');
  /**
   * Programs have their own identity only with Entra sign-in; development sign-in signs everything in as one person.
   */
  protected readonly entra = inject(SignIn).entra;
  protected readonly setupGuide = setupGuide;
  protected readonly objectIdGuide = objectIdGuide;
  protected readonly limits = limits;
  protected readonly kept = kept;
  /** The next daily reset, in the Admin's time zone (ADM-11); read on each render, so an open page never shows a past one. */
  protected get reset(): string {
    return when(nextUtcDay(new Date()));
  }

  protected set(change: Partial<Ai>): void {
    this.value.set({ ...this.value(), ...change });
  }

  /** Web lookup as it was when AI was unticked, so that ticking AI again puts it back. */
  private webBefore = true;

  /** Web lookup needs AI on: it is ticked with AI, unless it was unticked before, and off without it. */
  protected setEnabled(on: boolean): void {
    if (!on) {
      this.webBefore = this.value().webLookup === true;
    }
    this.set({ enabled: on });
    this.setWebLookup(on && this.webBefore);
  }

  protected readonly label = labelOf;

  /** Field errors (DSN-09), with the server's limits. */
  readonly checks = new FieldChecks((id) => this.problem(id));

  /** Checks every field before a save; shows each error and focuses the first. */
  check(): boolean {
    return this.checks.all(this.ids());
  }

  /** Whether a field would show an error on check, without showing it. */
  wouldRefuse(): boolean {
    return this.ids().some((id) => this.problem(id) !== null);
  }

  /** Whether a field shows an error now. */
  wrong(): boolean {
    return this.checks.any(this.ids());
  }

  /** Shows the errors of saved values a limit refuses, without changing them. */
  reveal(): void {
    this.checks.reveal(this.ids());
  }

  protected setLimit(key: LimitKey, text: string): void {
    this.set({ [key]: Number(text) });
    this.checks.typed(`${this.prefix()}-${key}`);
    // A day's limit decides whether its batch's fits.
    const batch = Object.entries(perDay).find(([, day]) => day === key)?.[0];
    if (batch !== undefined) {
      this.checks.typed(`${this.prefix()}-${batch}`);
    }
  }

  private ids(): string[] {
    return [...limits, ...kept]
      .map((l) => `${this.prefix()}-${l.key}`)
      .concat(`${this.prefix()}-apps`);
  }

  private problem(id: string): string | null {
    const text = typed(id);
    if (id === `${this.prefix()}-apps`) {
      return objectIdsProblem(text);
    }
    const setting = [...limits, ...kept].find((l) => id === `${this.prefix()}-${l.key}`);
    if (setting === undefined) {
      return null;
    }
    const day = perDay[setting.key];
    const dayText = day === undefined ? '' : typed(`${this.prefix()}-${day}`);
    const dayFits =
      day !== undefined &&
      limitProblem(settingsLimits[day as keyof typeof settingsLimits], dayText) === null;
    return (
      limitProblem(settingsLimits[setting.limit], text) ??
      (dayFits && Number(text) > Number(dayText)
        ? 'A batch cannot be allowed more than a day.'
        : null)
    );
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
