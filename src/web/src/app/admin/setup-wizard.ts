import { Component, computed, inject, output, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import { AiSettingsForm } from './ai-settings';
import { ChannelsForm, LicenseForm, destinationNames, modeHints, modeNames } from './cpt-parts';
import { durationOf, hoursOf } from './duration';

type Step = 'cpt' | 'updates' | 'notices' | 'ai' | 'review';

const steps: readonly { readonly id: Step; readonly text: string }[] = [
  { id: 'cpt', text: 'CPT codes' },
  { id: 'updates', text: 'Data updates' },
  { id: 'notices', text: 'Notifications' },
  { id: 'ai', text: 'AI features' },
  { id: 'review', text: 'Finish' },
];

/**
 * First-run setup (ADM-10): an Admin chooses CPT content, how data is updated, where notices go and whether AI
 * features are on, before anyone can use Breaking B. Nothing is saved until Finish, which the server saves whole or
 * not at all.
 */
@Component({
  selector: 'app-setup-wizard',
  imports: [AiSettingsForm, ChannelsForm, LicenseForm, Status],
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

    .count {
      margin: 0;
    }

    .option-hint {
      margin: 0 0 var(--space-2);
      padding-inline-start: var(--space-6);
    }
  `,
  template: `
    <h1>Set up Breaking B</h1>
    <p>Choose how this instance works. You can change each choice later in Administration.</p>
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
    <p class="count hint">Step {{ index() + 1 }} of {{ steps.length }}</p>
    <p role="status" class="hint">{{ notice() }}</p>
    @if (setup(); as s) {
      @switch (step()) {
        @case ('cpt') {
          <h2>CPT codes</h2>
          <p>
            Medicare prices most physician services by Current Procedural Terminology (CPT) codes,
            which the American Medical Association (AMA) owns. Breaking B can include them only if
            you accept the AMA license that CMS shows with its files.
          </p>
          <fieldset>
            <legend>Include</legend>
            @for (m of modes; track m) {
              <div class="check">
                <input
                  type="radio"
                  name="cpt-mode"
                  [id]="'mode-' + m"
                  [checked]="mode() === m"
                  [attr.aria-describedby]="'mode-hint-' + m"
                  (change)="choose(m)"
                />
                <label [for]="'mode-' + m">{{ modeNames[m] }}</label>
              </div>
              <p class="hint option-hint" [id]="'mode-hint-' + m">{{ modeHints[m] }}</p>
            }
          </fieldset>
          @if (mode() !== 'none') {
            @if (acceptance()) {
              <p><app-status kind="neutral">License accepted for this setup.</app-status></p>
              <p class="hint">
                Recommended: CPT codes from CMS files, adding your own AMA file if you license one;
                and AI use of CPT content with Foundry. Most searches are then answered from data
                Breaking B already has.
              </p>
            } @else {
              <app-license-form
                [cpt]="s.cpt"
                [mode]="$any(mode())"
                action="Accept and continue"
                (accepted)="acceptance.set($event)"
              />
            }
            <app-channels-form [channels]="channels()" (changed)="channels.set($event)" />
            <div class="check">
              <input
                id="setup-ai-cpt"
                type="checkbox"
                [checked]="aiCpt()"
                (change)="useAiCpt($any($event.target).checked)"
              />
              <label for="setup-ai-cpt">Use CPT content with AI</label>
            </div>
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
                          [checked]="aiUse().includes(d)"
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
                    Nothing here uses AI yet: no Foundry resource is connected and the MCP channel
                    is off.
                  </p>
                }
              }
            }
          }
        }
        @case ('updates') {
          <h2>Data updates</h2>
          <div class="field">
            <label for="setup-every">Check each dataset every, in hours</label>
            <input
              id="setup-every"
              type="number"
              min="1"
              max="744"
              [value]="hoursOf(ingestion().checkEvery)"
              (input)="setIngestion({ checkEvery: durationOf(+$any($event.target).value) })"
            />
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
            <input
              id="setup-years"
              type="number"
              min="0"
              [value]="ingestion().yearsBack ?? 0"
              (input)="setIngestion({ yearsBack: +$any($event.target).value })"
            />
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
        }
        @case ('notices') {
          <h2>Notifications</h2>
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
              (input)="webhook.set($any($event.target).value)"
            />
            <p class="hint">A public https:// address. It is shown and logged by its host only.</p>
          </div>
        }
        @case ('ai') {
          <h2>AI features</h2>
          <app-ai-settings
            [(value)]="ai"
            [terms]="s.webLookupTerms"
            [connected]="s.foundryConnected"
            prefix="setup-ai"
          />
        }
        @case ('review') {
          <h2>Finish</h2>
          <ul>
            <li>CPT codes: {{ modeNames[mode()] }}</li>
            <li>
              Next: the Licenses page, where you can accept the dental and contractor licenses and
              load data
            </li>
            <li>
              Check data every {{ hoursOf(ingestion().checkEvery) }} hours;
              {{
                ingestion().autoPublish !== false ? 'publish by itself' : 'publish after approval'
              }}
            </li>
            <li>Webhook: {{ webhookHost() }}</li>
            <li>
              AI features: {{ ai().enabled ? 'on' : 'off' }}; web lookup:
              {{ ai().webLookup ? 'on' : 'off' }}
            </li>
          </ul>
        }
      }
      <div class="actions">
        @if (index() > 0) {
          <button type="button" (click)="go(-1)">Back</button>
        }
        @if (step() === 'review') {
          <button type="button" class="primary" (click)="finish()">Finish setup</button>
        } @else {
          <button type="button" class="primary" [disabled]="!ready()" (click)="go(1)">Next</button>
        }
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
  readonly finished = output();
  private readonly api = inject(AdminApi);
  protected readonly setup = signal<Schemas['SetupResponse'] | null>(null);
  protected readonly failed = signal(false);
  protected readonly notice = signal('');
  protected readonly step = signal<Step>('cpt');
  protected readonly mode = signal<'none' | 'download' | 'upload'>('none');
  protected readonly acceptance = signal<Schemas['AcceptanceBody'] | null>(null);
  protected readonly channels = signal<Schemas['CptChannels']>({});
  protected readonly aiUse = signal<readonly string[]>([]);
  /** AI use of CPT content (CPT-05): off by default; its lines show only once it is on. */
  protected readonly aiCpt = signal(false);
  protected readonly webhook = signal('');
  /** The review shows the host only: the rest of the address may hold a secret. */
  protected readonly webhookHost = computed(() => {
    const address = this.webhook().trim();
    if (address === '') return 'none';
    return URL.canParse(address) ? new URL(address).host : 'not a valid address';
  });
  protected readonly ingestion = signal<Schemas['IngestionSettings']>({});
  protected readonly ai = signal<Schemas['AiSettings']>({});
  protected readonly steps = steps;
  protected readonly modes = ['none', 'download', 'upload'] as const;
  protected readonly modeNames = modeNames;
  protected readonly modeHints = modeHints;
  protected readonly destinationNames = destinationNames;
  protected readonly hoursOf = hoursOf;
  protected readonly durationOf = durationOf;
  protected readonly index = computed(() => steps.findIndex((s) => s.id === this.step()));
  /** CPT content needs an accepted license unless it is None. */
  protected readonly ready = computed(
    () => this.step() !== 'cpt' || this.mode() === 'none' || this.acceptance() !== null,
  );

  constructor() {
    this.read();
  }

  read(): void {
    this.failed.set(false);
    this.api.setup().subscribe({
      next: (setup) => {
        if (setup.complete) {
          this.finished.emit();
          return;
        }
        this.setup.set(setup);
        this.ingestion.set(setup.ingestion);
        this.ai.set(setup.ai);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  protected choose(mode: 'none' | 'download' | 'upload'): void {
    this.mode.set(mode);
    this.acceptance.set(null);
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
    if (!on) {
      this.aiUse.set([]);
    }
  }

  protected toggleAi(destination: string, on: boolean): void {
    this.aiUse.update((a) => (on ? [...a, destination] : a.filter((d) => d !== destination)));
  }

  protected setIngestion(change: Partial<Schemas['IngestionSettings']>): void {
    this.ingestion.update((i) => ({ ...i, ...change }));
  }

  protected go(by: number): void {
    this.step.set(steps[this.index() + by]?.id ?? this.step());
  }

  protected finish(): void {
    const cpt = this.setup()?.cpt;
    const none = this.mode() === 'none';
    this.notice.set('');
    this.api
      .finishSetup({
        cptMode: this.mode(),
        acceptance: none ? null : this.acceptance(),
        channels: none ? null : this.channels(),
        aiUse:
          none || !this.aiCpt()
            ? null
            : this.aiUse()
                .filter((d) =>
                  this.aiDestinations(this.setup()?.foundryConnected === true).includes(d),
                )
                .map((d) => ({ destination: d, confirmed: cpt?.aiStatements[d] ?? '' })),
        ingestion: this.ingestion(),
        ai: this.ai(),
        webhook: this.webhook().trim() === '' ? null : this.webhook().trim(),
      })
      .subscribe({
        next: () => {
          this.finished.emit();
        },
        error: (error: unknown) => {
          this.notice.set(refusal(error));
        },
      });
  }
}
