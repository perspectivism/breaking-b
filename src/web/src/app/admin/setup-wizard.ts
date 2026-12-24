import { Component, DestroyRef, computed, inject, output, signal, viewChild } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { focusLater, startAt } from '../shared/focus-later';
import { LoadBar } from '../shared/load-bar';
import { Status } from '../shared/status';
import { loadEnded } from '../core/setup-load';
import { AdminApi, refusal } from './admin-api';
import { AiSettingsForm } from './ai-settings';
import { ChannelsForm, channelNames, destinationNames, everyChannel } from './cpt-parts';
import { durationOf, hoursOf } from './duration';
import { FieldChecks, limitProblem, typed, webhookProblem } from '../shared/field-checks';
import { LicenseChecklist, acceptable, choiceOf, missingLicense } from './license-checklist';
import { settingsLimits } from './settings-limits';
import { yearChoices, yearsHint, yearsText } from './years';

/** One page with one button, or the two steps that choose each license and setting. */
type Step = 'start' | 'licenses' | 'options';

const steps: readonly { readonly id: Exclude<Step, 'start'>; readonly text: string }[] = [
  { id: 'licenses', text: 'Licenses' },
  { id: 'options', text: 'Options' },
];

/** What Finish did, for the screen that opens next: whether to load data, and a license it could not accept. */
export interface SetupDone {
  readonly load: boolean;
  readonly before: string;
}

/** How often the page looks how far the first load is, in milliseconds. */
const followEvery = 3000;

/**
 * First-run setup (ADM-10, ADR 0063). It opens on one page that lists the licenses and has one button: it accepts them
 * all, keeps the defaults, loads the current year and opens the worksheet. Medicare's files load from the moment
 * Breaking B starts, license texts first, and the page follows both by itself. Choosing instead takes two steps: the
 * licenses, each accepted with one box or all at once; then the options, shown as their defaults with the fields folded
 * under Change defaults. Finish saves the options and the CPT license whole or not at all, accepts the other licenses,
 * and hands over to the worksheet, which shows the load of the current year.
 */
@Component({
  selector: 'app-setup-wizard',
  imports: [AiSettingsForm, ChannelsForm, LicenseChecklist, LoadBar, Status],
  styleUrl: './admin.scss',
  styles: `
    // A numbered circle for each step, joined by a line: done steps show a check, the current one is filled (ADM-10).
    ol.steps {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: var(--space-2);
      margin: var(--space-4) 0 var(--space-2);
      padding: 0;
      list-style: none;
    }

    ol.steps li {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      color: var(--color-text-secondary);
    }

    ol.steps li + li::before {
      content: '';
      width: var(--space-5);
      border-top: 2px solid var(--color-line);
    }

    ol.steps .marker {
      display: inline-grid;
      place-items: center;
      width: 1.75rem;
      height: 1.75rem;
      border: 2px solid var(--color-control);
      border-radius: 50%;
      font-size: var(--font-size-small);
      font-weight: 600;
    }

    ol.steps .done {
      color: var(--color-text);
    }

    ol.steps .done .marker {
      border-color: var(--color-accent);
      color: var(--color-accent);
    }

    ol.steps [aria-current='step'] {
      color: var(--color-text);
      font-weight: 600;
    }

    ol.steps [aria-current='step'] .marker {
      border-color: var(--color-accent);
      background: var(--color-accent);
      color: var(--color-on-accent);
    }

    // One page, one button.
    :host:has(.start) {
      display: block;
      max-width: 42rem;
      margin-inline: auto;
    }

    .start {
      .card {
        padding: var(--space-3) var(--space-5);
      }

      section p {
        margin-block: var(--space-1);
        color: var(--color-text-secondary);
      }

      .lead {
        margin: 0 0 var(--space-4);
        color: var(--color-text-secondary);
        font-size: var(--font-size-large);
      }

      h2 {
        margin: 0;
        font-size: var(--font-size-body);
      }

      section {
        padding-block: var(--space-3);
      }

      section + section {
        border-top: 1px solid var(--color-line);
      }

      .primary {
        width: 100%;
        min-height: 4rem;
        margin-block: var(--space-4) var(--space-2);
        font-size: var(--font-size-large);
      }
    }

    // As tall as the row that replaces it once the text is here, so the button under the list stays put.
    .start section :is(summary, p.one-line) {
      min-height: 2rem;
      margin-block: 0;

      @media (width < 40rem) {
        min-height: 3.25rem;
      }
    }

    .loading-files {
      display: grid;
      gap: var(--space-2);
      margin-block: var(--space-4);

      p {
        margin: 0;
      }
    }

    .change h3 {
      margin: var(--space-5) 0 var(--space-2);
    }
  `,
  template: `
    <h1 id="setup-start" tabindex="-1">
      {{ step() === 'start' ? 'Start pricing in one click' : 'Set up Breaking B' }}
    </h1>
    @if (step() !== 'start') {
      <ol class="steps" aria-label="Setup steps">
        @for (s of steps; track s.id; let n = $index) {
          <li [class.done]="n < index()" [attr.aria-current]="s.id === step() ? 'step' : null">
            <span class="marker" aria-hidden="true">{{ n < index() ? '✓' : n + 1 }}</span>
            <span>{{ s.text }}</span>
            @if (n < index()) {
              <span class="visually-hidden">, done</span>
            }
          </li>
        }
      </ol>
    }
    @if (setup(); as s) {
      @switch (step()) {
        @case ('start') {
          <div class="start">
            @if (licenses(); as list) {
              @if (toAccept().length > 0) {
                <p class="lead">
                  Accept the {{ toAccept().length === 1 ? 'license' : 'licenses' }} below and
                  Breaking B does the rest: it loads Medicare's {{ year }} prices and opens your
                  first claim.
                </p>
                <div class="card">
                  @for (l of toAccept(); track l.id) {
                    <section [attr.aria-labelledby]="'start-' + l.id">
                      <h2 [id]="'start-' + l.id">{{ l.name }}</h2>
                      @if (readable(l)) {
                        <details>
                          <summary>Read the license and what you confirm</summary>
                          <p>Covers: {{ l.covers }}. Licensor: {{ l.holder }}.</p>
                          <pre tabindex="0" [attr.aria-label]="l.name + ': license text'">{{
                            l.text
                          }}</pre>
                          <p>Accepting it confirms:</p>
                          <ul>
                            @for (statement of l.statements; track $index) {
                              <li>{{ statement }}</li>
                            }
                            @if (l.id === 'ama') {
                              @for (statement of aiStatements(); track $index) {
                                <li>{{ statement }}</li>
                              }
                            }
                          </ul>
                        </details>
                      } @else if (reading()) {
                        <p class="one-line">
                          <app-status kind="info">Getting the license text…</app-status>
                        </p>
                      } @else {
                        <!-- As tall as a license that can be read, so the button stays put when its text comes. -->
                        <details>
                          <summary>
                            <app-status kind="caution">Not available yet. Why?</app-status>
                          </summary>
                          <p>
                            The website that has this license did not answer. Breaking B keeps
                            trying; this page shows it as soon as it can be read. You can also start
                            without it: Breaking B tries again every hour and tells you when it is
                            ready to accept.
                          </p>
                        </details>
                      }
                    </section>
                  }
                </div>
              } @else {
                <p class="lead">
                  Breaking B loads Medicare's {{ year }} prices and opens your first claim.
                </p>
              }
              @if (failure()) {
                <p role="alert" id="setup-failure" tabindex="-1">
                  <app-status kind="critical">Not started</app-status> {{ failure() }}
                </p>
              }
              <button
                type="button"
                class="primary"
                [attr.aria-disabled]="busy() || reading()"
                (click)="startNow()"
              >
                {{
                  reading()
                    ? 'Getting the licenses ready…'
                    : unread().length > 0 && offered().length > 0
                      ? 'Accept ' + offered().length + ' and start pricing'
                      : offered().length > 0
                        ? 'Accept all and start pricing'
                        : 'Start pricing'
                }}
              </button>
              @if (accepts()) {
                <p class="hint">{{ accepts() }}</p>
              }
              @if (offersCpt()) {
                <ul class="hint">
                  <li>
                    CPT codes can then be used in the web app, REST API, exports, archived files and
                    MCP server.
                  </li>
                  <li>
                    AI programs you connect through MCP
                    {{ s.foundryConnected ? 'and your Microsoft Foundry models' : '' }} can receive
                    CPT codes.
                  </li>
                  <li>
                    Breaking B uses Medicare's own lists of the codes and modifiers that change what
                    it pays. If Medicare changes a list later, you see what changed before it is
                    used.
                  </li>
                </ul>
              }
              <p class="hint">
                To decide each of these yourself,
                <button type="button" class="link" [attr.aria-disabled]="busy()" (click)="choose()">
                  choose licenses and settings</button
                >. You can also change them later under Administration.
              </p>
              <!-- The files load from the moment Breaking B starts, before anyone opens this page. -->
              <div class="loading-files">
                <app-load-bar [next]="nextStep()" [progress]="progress()" />
                @if (reading()) {
                  <p>
                    <strong>{{ slow() ? 'This takes longer than usual.' : 'One moment.' }}</strong>
                    {{
                      slow()
                        ? 'Breaking B keeps trying to reach the websites that have the licenses. If it stays like this, check that this computer or server can reach the internet and that data loading is running.'
                        : 'The licenses are read first; then you can start.'
                    }}
                  </p>
                } @else if (!loaded()) {
                  <p>
                    <strong>You can start right away.</strong> Accept the licenses and enter your
                    first claim. Each price becomes available as soon as it is ready.
                  </p>
                }
              </div>
            } @else if (licensesFailed()) {
              <p role="alert">
                <app-status kind="critical">The licenses could not be read.</app-status>
                <button type="button" (click)="readLicenses()">Try again</button>
              </p>
            } @else {
              <p class="hint">Reading the licenses…</p>
            }
          </div>
        }
        @case ('licenses') {
          <h2 id="setup-licenses" tabindex="-1">Licenses</h2>
          <p>
            Some codes in Medicare's files belong to others: CPT codes to the American Medical
            Association, dental codes to the American Dental Association, provider taxonomy codes to
            the National Uniform Claim Committee. Breaking B loads them only under a license you
            accept. Without any, it prices HCPCS Level II codes, such as drugs, supplies, equipment
            and ambulance services.
          </p>
          @if (licenses(); as list) {
            <app-license-checklist [licenses]="list" [(chosen)]="chosen" [level]="3" />
            @if (missing(); as m) {
              <p role="alert">
                <app-status kind="caution">{{ m }}</app-status>
              </p>
            }
          } @else if (licensesFailed()) {
            <p role="alert">
              <app-status kind="critical">The licenses could not be read.</app-status>
              <button type="button" (click)="readLicenses()">Try again</button>
            </p>
          } @else {
            <p class="hint">Reading…</p>
          }
        }
        @case ('options') {
          <h2 id="setup-options" tabindex="-1">Options</h2>
          <p>
            These suit most people. To change any of them later, choose Administration at the top of
            the page, then Settings or Licenses.
          </p>
          <ul>
            <li>Licenses: {{ licenseSummary() }}</li>
            @if (cpt()) {
              <li>CPT codes shown in: {{ channelList() }}</li>
              @if (aiStatements().length > 0) {
                <li>
                  Finish setup also confirms:
                  <ul>
                    @for (statement of aiStatements(); track $index) {
                      <li>{{ statement }}</li>
                    }
                  </ul>
                </li>
              }
              <li class="choice">
                <label class="check">
                  <input
                    type="checkbox"
                    [checked]="useLists()"
                    (change)="useLists.set($any($event.target).checked)"
                  />
                  <span
                    >Use the lists of codes and modifiers that change what Medicare pays, as
                    Medicare's manuals publish them. Without this, claims that need them are not
                    priced until you save them on the CPT content page.</span
                  >
                </label>
              </li>
            }
            <li>
              Medicare data: checked for new files every
              {{ hoursOf(ingestion().checkEvery) }} hours;
              {{
                ingestion().autoPublish !== false
                  ? 'a release that passes every check is used automatically'
                  : 'each release waits for approval'
              }}; earlier years loaded: {{ yearsText(+(ingestion().yearsBack ?? 0)).toLowerCase() }}
            </li>
            <li>
              Notifications: on the Status page{{ webhook().trim() ? ' and ' + webhookHost() : '' }}
            </li>
            <li>
              AI features: {{ ai().enabled ? 'on' : 'off' }}; web lookup:
              {{ ai().webLookup ? 'on' : 'off' }}
            </li>
          </ul>
          <p>
            Finish loads Medicare's prices for {{ year }} and opens the worksheet, which shows how
            far the load has got.
            @if (progress()?.nextYear; as next) {
              Medicare has already published prices for {{ next }}, so those load too.
            } @else if (loaded()) {
              Medicare has not published prices for {{ year + 1 }} yet. They will download
              automatically when it does.
            } @else {
              Prices for {{ year + 1 }} download automatically when Medicare publishes them.
            }
          </p>
          <details
            class="change"
            [open]="changing()"
            (toggle)="changing.set($any($event.target).open)"
          >
            <summary>Change defaults</summary>
            @if (cpt()) {
              <h3>CPT codes</h3>
              <app-channels-form [channels]="channels()" (changed)="channels.set($event)" />
              <p class="hint">Untick any place where your license does not allow CPT codes.</p>
              <div class="check">
                <input
                  id="setup-ai-cpt"
                  type="checkbox"
                  [checked]="aiCpt()"
                  (change)="useAiCpt($any($event.target).checked)"
                />
                <label for="setup-ai-cpt">Use CPT content with AI</label>
              </div>
              <p class="hint">
                Recommended with Foundry: most searches are then answered from data Breaking B
                already has, before any web lookup.
              </p>
              @if (aiCpt()) {
                @if (aiDestinations(s.foundryConnected); as list) {
                  @if (list.length > 0) {
                    <fieldset>
                      <legend>Confirm each use</legend>
                      @for (d of list; track d) {
                        <div class="check">
                          <input
                            type="checkbox"
                            [id]="'setup-ai-' + d"
                            [checked]="!aiNot().includes(d)"
                            (change)="toggleAi(d, $any($event.target).checked)"
                          />
                          <label [for]="'setup-ai-' + d"
                            >{{ destinationNames[d] }}: {{ s.cpt.aiStatements[d] }}</label
                          >
                        </div>
                      }
                    </fieldset>
                  } @else {
                    <p class="hint">
                      Nothing here uses AI yet: Microsoft Foundry is not connected, and MCP server
                      is not ticked above.
                    </p>
                  }
                }
              }
            }
            <h3>Medicare data</h3>
            <div class="field">
              <label for="setup-every">Check each dataset every, in hours (1 to 744)</label>
              <input
                id="setup-every"
                type="number"
                step="any"
                [value]="hoursOf(ingestion().checkEvery)"
                [attr.aria-invalid]="checks.error('setup-every') ? true : null"
                [attr.aria-describedby]="checks.describedBy('setup-every')"
                (input)="
                  setIngestion({ checkEvery: durationOf(+$any($event.target).value) });
                  checks.typed('setup-every')
                "
                (blur)="checks.leave('setup-every')"
              />
              @if (checks.error('setup-every'); as message) {
                <p class="error" id="setup-every-error">{{ message }}</p>
              }
            </div>
            <div class="check">
              <input
                id="setup-publish"
                type="checkbox"
                [checked]="ingestion().autoPublish !== false"
                (change)="setIngestion({ autoPublish: $any($event.target).checked })"
              />
              <label for="setup-publish"
                >Publish a release that passes every check without asking</label
              >
            </div>
            <div class="field">
              <label for="setup-years">Earlier years to load</label>
              <select
                id="setup-years"
                [attr.aria-invalid]="checks.error('setup-years') ? true : null"
                [attr.aria-describedby]="checks.describedBy('setup-years', 'setup-years-hint')"
                (change)="
                  setIngestion({ yearsBack: +$any($event.target).value });
                  checks.typed('setup-years')
                "
                (blur)="checks.leave('setup-years')"
              >
                @for (y of yearChoices(+(ingestion().yearsBack ?? 0)); track y) {
                  <option [value]="y" [selected]="y === +(ingestion().yearsBack ?? 0)">
                    {{ yearsText(y) }}
                  </option>
                }
              </select>
              <p id="setup-years-hint" class="hint">
                {{ yearsHint(+(ingestion().yearsBack ?? 0)) }}
              </p>
              @if (checks.error('setup-years'); as message) {
                <p class="error" id="setup-years-error">{{ message }}</p>
              }
            </div>
            <div class="check">
              <input
                id="setup-loads"
                type="checkbox"
                [checked]="ingestion().userLoads !== false"
                (change)="setIngestion({ userLoads: $any($event.target).checked })"
              />
              <label for="setup-loads">Users may load data from the Medicare data page</label>
            </div>
            <h3>Notifications</h3>
            <p>
              Held releases, changed sources and other notices for Admins appear on the Status page.
              To also receive each one elsewhere, add a webhook.
            </p>
            <div class="field">
              <label for="setup-webhook">Webhook address (optional)</label>
              <input
                id="setup-webhook"
                type="url"
                inputmode="url"
                [value]="webhook()"
                [attr.aria-invalid]="checks.error('setup-webhook') ? true : null"
                [attr.aria-describedby]="checks.describedBy('setup-webhook', 'setup-webhook-hint')"
                (input)="webhook.set($any($event.target).value); checks.typed('setup-webhook')"
                (blur)="checks.leave('setup-webhook')"
              />
              <p id="setup-webhook-hint" class="hint">
                A public https:// address. It is shown and logged by its host only.
              </p>
              @if (checks.error('setup-webhook'); as message) {
                <p class="error" id="setup-webhook-error">{{ message }}</p>
              }
            </div>
            <h3>AI features</h3>
            <app-ai-settings
              [(value)]="ai"
              [terms]="s.webLookupTerms"
              [connected]="s.foundryConnected"
              prefix="setup-ai"
            />
          </details>
        }
      }
      @if (step() !== 'start') {
        <div class="actions">
          <button type="button" class="back" [disabled]="busy()" (click)="go(-1)">
            <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M19 12H5M11 6l-6 6 6 6" /></svg
            >Back
          </button>
          @if (step() === 'options') {
            <button type="button" class="primary" [disabled]="busy()" (click)="finish()">
              Finish setup
            </button>
          } @else {
            <button type="button" class="primary" (click)="go(1)">Next</button>
          }
        </div>
      }
      <div class="loading" [attr.aria-busy]="busy()">
        @if (busy()) {
          <progress aria-label="Finishing setup"></progress>
        }
        <p role="status" class="hint" id="setup-notice" tabindex="-1">{{ notice() }}</p>
      </div>
    } @else if (failed()) {
      <p role="alert">
        <app-status kind="critical">Setup could not be read.</app-status>
        <button type="button" (click)="read()">Try again</button>
      </p>
    } @else {
      <p class="hint">Reading…</p>
    }
  `,
})
export class SetupWizard {
  readonly finished = output<SetupDone>();
  private readonly api = inject(AdminApi);
  protected readonly year = new Date().getFullYear();
  protected readonly setup = signal<Schemas['SetupResponse'] | null>(null);
  protected readonly failed = signal(false);
  protected readonly licenses = signal<readonly Schemas['LicenseItem'][] | null>(null);
  protected readonly licensesFailed = signal(false);
  /** The IDs of the licenses ticked to accept; none until the Admin ticks them. */
  protected readonly chosen = signal<readonly string[]>([]);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  protected readonly step = signal<Step>('start');
  /** Change defaults is open: by the Admin, or to show a field's error. */
  protected readonly changing = signal(false);
  /** Once its license is accepted, CPT content is served in the channels the Admin keeps selected (CPT-10, ADR 0067). */
  protected readonly channels = signal<Schemas['CptChannels']>(everyChannel);
  /** AI use of CPT content (CPT-05): on by default, for each destination not unticked. */
  protected readonly aiCpt = signal(true);
  protected readonly aiNot = signal<readonly string[]>([]);
  private readonly aiUse = computed(() =>
    this.aiCpt()
      ? this.aiDestinations(this.setup()?.foundryConnected === true).filter(
          (d) => !this.aiNot().includes(d),
        )
      : [],
  );
  /** What the button confirms for AI, in full beside it: a person makes these statements, so none is out of sight. */
  protected readonly aiStatements = computed(() =>
    this.aiUse().map((d) => this.setup()?.cpt.aiStatements[d] ?? ''),
  );
  protected readonly webhook = signal('');
  /** The summary shows the host only: the rest of the address may hold a secret. */
  protected readonly webhookHost = computed(() => {
    const address = this.webhook().trim();
    return URL.canParse(address) ? new URL(address).host : 'an address that is not valid';
  });
  protected readonly ingestion = signal<Schemas['IngestionSettings']>({});
  protected readonly ai = signal<Schemas['AiSettings']>({});
  protected readonly steps = steps;
  protected readonly destinationNames = destinationNames;
  protected readonly hoursOf = hoursOf;
  protected readonly durationOf = durationOf;
  protected readonly index = computed(() => steps.findIndex((s) => s.id === this.step()));
  protected readonly yearChoices = yearChoices;
  protected readonly yearsText = yearsText;
  protected readonly yearsHint = yearsHint;
  private readonly aiForm = viewChild(AiSettingsForm);

  /** The CPT license is among those chosen. */
  protected readonly cpt = computed(() => this.chosen().includes('ama'));
  /** The licenses the one button accepts: those with their text read. */
  protected readonly offered = computed(() => acceptable(this.licenses() ?? []));
  /** Medicare's published lists are used as soon as they are read (ADR 0021): on unless the Admin says otherwise. */
  protected readonly useLists = signal(true);
  /** The button accepts the CPT license; said while its text still comes too, so the page does not grow under a reader. */
  protected readonly offersCpt = computed(() =>
    (this.reading() ? this.toAccept() : this.offered()).some((l) => l.id === 'ama'),
  );
  /** Every license not held yet: those that can be accepted, and those whose text is still to come. */
  protected readonly toAccept = computed(() => (this.licenses() ?? []).filter((l) => !l.holds));
  /** Those whose text is not here, so nobody can accept them yet. */
  protected readonly unread = computed(() => this.toAccept().filter((l) => !this.readable(l)));
  /** What the button accepts. While the texts come in it says what it will: all of them. */
  protected readonly accepts = computed(() => {
    const [all, some] = [this.toAccept().length, this.offered().length];
    if (all === 0 || (some === 0 && !this.reading())) {
      return '';
    }
    if (this.reading() || some === all) {
      return all === 1
        ? 'Choosing this accepts the license above and confirms its statements.'
        : 'Choosing this accepts every license above and confirms its statements.';
    }
    return some === 1
      ? 'Choosing this accepts the one license above that can be read and confirms its statements.'
      : `Choosing this accepts the ${String(some)} licenses above that can be read and confirms their statements.`;
  });
  /** What to do on the first page, said with how far the load is. */
  protected readonly nextStep = computed(() => {
    const licenses = this.reading() ? this.toAccept().length : this.offered().length;
    return licenses === 0
      ? 'Choose Start pricing above.'
      : `Accept the ${licenses === 1 ? 'license' : 'licenses'} above to start pricing.`;
  });
  protected readonly progress = signal<Schemas['SetupProgress'] | null>(null);
  protected readonly loaded = computed(() => {
    const progress = this.progress();
    return progress !== null && loadEnded(progress);
  });
  /** License texts are read before any file, so until files are checked the missing ones are on their way. */
  protected readonly reading = computed(
    () => this.unread().length > 0 && this.progress()?.checking !== true,
  );
  /** The licenses take seconds; after a minute something is in the way, and the page says so. */
  protected readonly slow = signal(false);
  private readonly patience = setTimeout(() => {
    this.slow.set(true);
  }, 60_000);

  protected readable(license: Schemas['LicenseItem']): boolean {
    return license.text !== null && license.waiting === null;
  }
  /** Why the last try did not start, said above the button that was pressed. */
  protected readonly failure = signal('');
  protected readonly missing = computed(() => missingLicense(this.licenses() ?? [], this.chosen()));
  /** What Finish accepts, and what is accepted already. */
  protected readonly licenseSummary = computed(() => {
    const names = (those: (l: Schemas['LicenseItem']) => boolean) =>
      (this.licenses() ?? [])
        .filter(those)
        .map((l) => l.name)
        .join(', ');
    const chosen = names((l) => this.chosen().includes(l.id));
    const held = names((l) => l.holds === true);
    return (
      [chosen, held && `already accepted: ${held}`].filter(Boolean).join('; ') ||
      'none; you can accept them later on the Licenses page'
    );
  });
  protected readonly channelList = computed(
    () =>
      channelNames
        .filter((c) => this.channels()[c.key] === true)
        // MCP serves them only with its statement.
        .filter((c) => c.key !== 'mcp' || this.aiUse().includes('mcp'))
        .map((c) => c.text.split(',')[0])
        .join(', ') || 'nowhere yet',
  );

  /** Field errors (DSN-09), checked on leaving a field and on Finish; Finish stays enabled. */
  protected readonly checks = new FieldChecks((id) => this.problem(id));

  constructor() {
    // The page follows the first load by itself: a license text appears, and the count grows, without a reload.
    const timer = setInterval(() => {
      if (this.setup() !== null && !this.busy() && !document.hidden) {
        this.follow();
      }
    }, followEvery);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(timer);
      clearTimeout(this.patience);
    });
    this.read();
  }

  private follow(): void {
    this.api.setupProgress().subscribe({
      next: (progress) => {
        this.progress.set(progress);
      },
      error: () => {
        // The next look says; the page works without the count.
      },
    });
    if (this.unread().length > 0) {
      this.api.licenses().subscribe({
        next: (body) => {
          this.showLicenses(body.licenses);
        },
        error: () => {
          // What is shown stands.
        },
      });
    }
  }

  read(): void {
    this.failed.set(false);
    this.api.setup().subscribe({
      next: (setup) => {
        if (setup.complete) {
          this.finished.emit({ load: false, before: '' });
          return;
        }
        this.setup.set(setup);
        this.ingestion.set(setup.ingestion);
        this.ai.set(setup.ai);
        this.readLicenses();
        this.follow();
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  /** Shows the licenses as they are now, and says whether one the Admin ticked has another text than the one read. */
  private async readAgain(): Promise<boolean> {
    try {
      return this.showLicenses((await firstValueFrom(this.api.licenses())).licenses);
    } catch {
      // What is shown stands; the refusal says what to do.
      return false;
    }
  }

  private showLicenses(now: readonly Schemas['LicenseItem'][]): boolean {
    const before = this.licenses() ?? [];
    const other = this.chosen().filter((id) => {
      const [was, is] = [before.find((l) => l.id === id), now.find((l) => l.id === id)];
      return was !== undefined && was.textSha256 !== is?.textSha256;
    });
    this.licenses.set(now);
    if (other.length > 0) {
      this.chosen.update((c) => c.filter((id) => !other.includes(id)));
    }
    return other.length > 0;
  }

  protected readLicenses(): void {
    this.licensesFailed.set(false);
    this.api.licenses().subscribe({
      next: (body) => {
        this.licenses.set(body.licenses);
      },
      error: () => {
        this.licensesFailed.set(true);
      },
    });
  }

  private problem(id: string): string | null {
    switch (id) {
      case 'setup-every':
        return limitProblem(settingsLimits.checkEveryHours, typed(id));
      case 'setup-years':
        return limitProblem(settingsLimits.yearsBack, typed(id));
      case 'setup-webhook':
        return this.webhook().trim() === '' ? null : webhookProblem(this.webhook());
      default:
        return null;
    }
  }

  /** The AI destinations that would receive CPT content: Foundry when connected, MCP when its channel is on. */
  protected aiDestinations(foundryConnected: boolean): readonly string[] {
    return [
      ...(foundryConnected ? ['foundry'] : []),
      ...(this.channels().mcp === true ? ['mcp'] : []),
    ];
  }

  protected useAiCpt(on: boolean): void {
    this.aiCpt.set(on);
    this.aiNot.set([]);
  }

  protected toggleAi(destination: string, on: boolean): void {
    this.aiNot.update((a) => (on ? a.filter((d) => d !== destination) : [...a, destination]));
  }

  protected setIngestion(change: Partial<Schemas['IngestionSettings']>): void {
    this.ingestion.update((i) => ({ ...i, ...change }));
  }

  protected go(by: number): void {
    if (by > 0 && this.missing() !== null) {
      return;
    }
    this.notice.set('');
    this.step.set(steps[this.index() + by]?.id ?? 'start');
    // The first page's button uses the defaults, as it says. What was changed on the other pages waits for them.
    if (this.step() === 'start') {
      this.kept = this.options();
      this.reset();
    }
    startAt(`setup-${this.step()}`);
  }

  /** Puts back the options as they are now; null while the first page has none to put back. */
  private kept: (() => void) | null = null;

  private options(): () => void {
    const [ingestion, ai, channels] = [this.ingestion(), this.ai(), this.channels()];
    const [webhook, useLists, aiCpt] = [this.webhook(), this.useLists(), this.aiCpt()];
    const aiNot = this.aiNot();
    return () => {
      this.ingestion.set(ingestion);
      this.ai.set(ai);
      this.channels.set(channels);
      this.webhook.set(webhook);
      this.useLists.set(useLists);
      this.aiCpt.set(aiCpt);
      this.aiNot.set(aiNot);
    };
  }

  private reset(): void {
    const setup = this.setup();
    if (setup) {
      this.ingestion.set(setup.ingestion);
      this.ai.set(setup.ai);
    }
    this.channels.set(everyChannel);
    this.webhook.set('');
    this.useLists.set(true);
    this.useAiCpt(true);
    this.failure.set('');
  }

  /** Accepts every license offered and keeps the defaults: the person's one deliberate choice (CPT-04). */
  protected async startNow(): Promise<void> {
    if (this.busy() || this.reading()) {
      return;
    }
    const before = this.chosen();
    this.chosen.set(this.offered().map((l) => l.id));
    await this.finish();
    // Not finished: nothing stays ticked that the person did not tick.
    if (this.failedToFinish) {
      this.chosen.update((c) => before.filter((id) => c.includes(id)));
    }
  }

  protected choose(): void {
    if (!this.busy()) {
      this.notice.set('');
      this.kept?.();
      this.kept = null;
      this.step.set('licenses');
      startAt('setup-licenses');
    }
  }

  private failedToFinish = false;

  /** The folded fields pass their checks; if not, Change defaults opens and the first error takes focus. */
  private optionsAreRight(): boolean {
    const ids = ['setup-every', 'setup-years', 'setup-webhook'];
    const wrong =
      ids.some((id) => this.problem(id) !== null) || this.aiForm()?.wouldRefuse() === true;
    if (!wrong) {
      return true;
    }
    this.changing.set(true);
    // Each check focuses its first error after the fold has opened.
    return this.checks.all(ids) && this.aiForm()?.check() !== false;
  }

  protected async finish(): Promise<void> {
    // The first page shows no option to be wrong: they are the server's defaults.
    if (this.busy() || (this.step() === 'options' && !this.optionsAreRight())) {
      return;
    }
    const setup = this.setup();
    const licenses = this.licenses() ?? [];
    const chosen = licenses.filter((l) => this.chosen().includes(l.id));
    const ama = chosen.find((l) => l.id === 'ama');
    const others = chosen.filter((l) => l.id !== 'ama');
    this.failedToFinish = false;
    this.failure.set('');
    this.busy.set(true);
    this.notice.set('Saving setup…');
    try {
      // The CPT license and every option are saved together, or none of them is.
      await firstValueFrom(
        this.api.finishSetup({
          cptMode: ama ? 'download' : 'none',
          acceptance: ama
            ? {
                mode: 'download',
                textSha256: ama.textSha256 ?? '',
                confirmed: [...ama.statements],
                endsOn: null,
              }
            : null,
          channels: ama ? this.channels() : null,
          aiUse: ama
            ? this.aiUse().map((d) => ({
                destination: d,
                confirmed: setup?.cpt.aiStatements[d] ?? '',
              }))
            : null,
          ingestion: this.ingestion(),
          ai: this.ai(),
          webhook: this.webhook().trim() === '' ? null : this.webhook().trim(),
          // Kept without the license too: its lists are then used once someone accepts it (ADR 0021).
          useMedicareLists: this.useLists(),
        }),
      );
    } catch (error) {
      this.failedToFinish = true;
      // A license's text may be what changed: the new one shows, and a tick given to the old one goes.
      if ((await this.readAgain()) && this.step() !== 'start') {
        this.step.set('licenses');
      }
      this.busy.set(false);
      this.notice.set(this.step() === 'start' ? '' : refusal(error));
      this.failure.set(this.step() === 'start' ? refusal(error) : '');
      focusLater('setup-failure', 'setup-notice');
      return;
    }

    // Setup is saved; a license refused now is said on the worksheet, and stays on the Licenses page to accept.
    let before = '';
    if (others.length > 0) {
      this.notice.set('Accepting the licenses…');
      try {
        await firstValueFrom(this.api.acceptLicenses({ choices: others.map(choiceOf) }));
      } catch (error) {
        before = `Setup is finished, but the licenses were not accepted: ${refusal(error)} Accept them on the Licenses page. `;
      }
    }
    this.finished.emit({ load: true, before });
  }
}
