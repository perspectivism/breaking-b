import { Component, inject, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import { AiSettingsForm } from './ai-settings';
import { durationOf, hoursOf } from './duration';
import { FieldChecks, limitProblem, objectIdsProblem, typed } from '../shared/field-checks';
import { Said } from '../shared/said';
import { settingsLimits } from './settings-limits';
import { yearChoices, yearsHint, yearsText } from './years';

type Ingestion = Schemas['IngestionSettings'];
type Bounds = Schemas['PublicationBounds'];

const boundFields: readonly {
  readonly key: keyof Bounds & keyof typeof settingsLimits;
  readonly text: string;
}[] = [
  { key: 'rowChangePercent', text: 'Warning above this percent of rows removed' },
  { key: 'extremeRatio', text: 'Extreme change: times larger or smaller' },
  { key: 'extremeShare', text: 'Critical above this percent of amounts with an extreme change' },
  { key: 'largeChangePercent', text: 'Large change: percent an amount moves' },
  { key: 'largeChangeShare', text: 'Warning above this percent of amounts with a large change' },
];

/**
 * The Settings screen (ADM-01, ADM-03, ADM-09): each section saved whole and checked by the server, which audits
 * every change. Export downloads every section; import applies a file, never the CPT section.
 */
@Component({
  selector: 'app-settings-page',
  imports: [AiSettingsForm, RouterLink, Status],
  styleUrl: './admin.scss',
  template: `
    <h1>Settings</h1>
    @if (ingestion(); as i) {
      <section aria-labelledby="settings-ingestion">
        <h2 id="settings-ingestion">Data updates</h2>
        <div class="field">
          <label for="check-every">Check each dataset every, in hours (1 to 744)</label>
          <input
            id="check-every"
            type="number"
            step="any"
            [value]="hoursOf(i.checkEvery)"
            [attr.aria-invalid]="checks.error('check-every') ? true : null"
            [attr.aria-describedby]="checks.describedBy('check-every')"
            (input)="
              setIngestion('checkEvery', durationOf(+$any($event.target).value));
              checks.typed('check-every')
            "
            (blur)="checks.leave('check-every')"
          />
          @if (checks.error('check-every'); as message) {
            <p class="error" id="check-every-error">{{ message }}</p>
          }
        </div>
        @for (f of switches; track f.key) {
          <div class="check">
            <input
              type="checkbox"
              [id]="'ing-' + f.key"
              [checked]="i[f.key] === true"
              (change)="setIngestion(f.key, $any($event.target).checked)"
            />
            <label [for]="'ing-' + f.key">{{ f.text }}</label>
          </div>
        }
        <div class="field">
          <label for="years-back">Earlier years to load</label>
          <select
            id="years-back"
            [attr.aria-invalid]="checks.error('years-back') ? true : null"
            [attr.aria-describedby]="checks.describedBy('years-back', 'years-back-hint')"
            (change)="
              setIngestion('yearsBack', +$any($event.target).value); checks.typed('years-back')
            "
            (blur)="checks.leave('years-back')"
          >
            @for (y of yearChoices(+(i.yearsBack ?? 0)); track y) {
              <option [value]="y" [selected]="y === +(i.yearsBack ?? 0)">{{ yearsText(y) }}</option>
            }
          </select>
          <p id="years-back-hint" class="hint">{{ yearsHint }}</p>
          @if (checks.error('years-back'); as message) {
            <p class="error" id="years-back-error">{{ message }}</p>
          }
        </div>
        <div class="field">
          <label for="user-years">How many years back users may load (empty: no limit)</label>
          <input
            id="user-years"
            type="number"
            [value]="i.userLoadYearsBack ?? ''"
            [attr.aria-invalid]="checks.error('user-years') ? true : null"
            [attr.aria-describedby]="checks.describedBy('user-years')"
            (input)="
              setIngestion(
                'userLoadYearsBack',
                $any($event.target).value === '' ? null : +$any($event.target).value
              );
              checks.typed('user-years')
            "
            (blur)="checks.leave('user-years')"
          />
          @if (checks.error('user-years'); as message) {
            <p class="error" id="user-years-error">{{ message }}</p>
          }
        </div>
        <div class="field">
          <label for="loading-apps">Applications that may load data, one object ID per line</label>
          <textarea
            id="loading-apps"
            rows="3"
            [value]="(i.loadingApplications ?? []).join('\\n')"
            [attr.aria-invalid]="checks.error('loading-apps') ? true : null"
            [attr.aria-describedby]="checks.describedBy('loading-apps')"
            (input)="
              setIngestion('loadingApplications', lines($any($event.target).value));
              checks.typed('loading-apps')
            "
            (blur)="checks.leave('loading-apps')"
          ></textarea>
          @if (checks.error('loading-apps'); as message) {
            <p class="error" id="loading-apps-error">{{ message }}</p>
          }
        </div>
        <fieldset>
          <legend>Report changes from the release before</legend>
          <p class="hint">
            A release is published either way. Removing more than half of a table's rows is always
            critical.
          </p>
          @for (b of boundFields; track b.key) {
            <div class="field">
              <label [for]="'bound-' + b.key">{{ b.text }}</label>
              <input
                type="number"
                step="any"
                [id]="'bound-' + b.key"
                [value]="i.bounds?.[b.key] ?? ''"
                [attr.aria-invalid]="checks.error('bound-' + b.key) ? true : null"
                [attr.aria-describedby]="checks.describedBy('bound-' + b.key)"
                (input)="
                  setBound(b.key, +$any($event.target).value); checks.typed('bound-' + b.key)
                "
                (blur)="checks.leave('bound-' + b.key)"
              />
              @if (checks.error('bound-' + b.key); as message) {
                <p class="error" [id]="'bound-' + b.key + '-error'">{{ message }}</p>
              }
            </div>
          }
        </fieldset>
        <div class="field">
          <label for="dataset-settings">Settings of single datasets, as JSON</label>
          <textarea
            id="dataset-settings"
            rows="6"
            [value]="datasets()"
            [attr.aria-invalid]="checks.error('dataset-settings') ? true : null"
            [attr.aria-describedby]="checks.describedBy('dataset-settings')"
            (input)="datasets.set($any($event.target).value); checks.typed('dataset-settings')"
            (blur)="checks.leave('dataset-settings')"
          ></textarea>
          @if (checks.error('dataset-settings'); as message) {
            <p class="error" id="dataset-settings-error">{{ message }}</p>
          }
        </div>
        <button type="button" class="primary" (click)="saveIngestion()">Save data updates</button>
        <p role="status" class="hint">{{ said.at('ingestion') }}</p>
      </section>

      <section aria-labelledby="settings-retention">
        <h2 id="settings-retention">Bulk jobs</h2>
        <div class="field">
          <label for="bulk-hours">Keep bulk jobs and their results, in hours (1 to 720)</label>
          <input
            id="bulk-hours"
            type="number"
            [value]="retention()"
            [attr.aria-invalid]="checks.error('bulk-hours') ? true : null"
            [attr.aria-describedby]="checks.describedBy('bulk-hours')"
            (input)="retention.set(+$any($event.target).value); checks.typed('bulk-hours')"
            (blur)="checks.leave('bulk-hours')"
          />
          @if (checks.error('bulk-hours'); as message) {
            <p class="error" id="bulk-hours-error">{{ message }}</p>
          }
        </div>
        <button type="button" class="primary" (click)="saveRetention()">Save bulk jobs</button>
        <p role="status" class="hint">{{ said.at('retention') }}</p>
      </section>

      <section aria-labelledby="settings-ai">
        <h2 id="settings-ai">AI features</h2>
        @if (terms(); as t) {
          <app-ai-settings [(value)]="ai" [terms]="t" [connected]="connected()" />
        }
        <button type="button" class="primary" (click)="saveAi()">Save AI features</button>
        <p role="status" class="hint">{{ said.at('ai') }}</p>
      </section>

      <section aria-labelledby="settings-cpt">
        <h2 id="settings-cpt">CPT content</h2>
        <p>Changed only on the <a routerLink="/admin/cpt">CPT content page</a>, under a license.</p>
      </section>

      <section aria-labelledby="settings-file">
        <h2 id="settings-file">Export and import</h2>
        <p class="hint">
          An import applies every section it holds but CPT content, and changes nothing if any is
          refused.
        </p>
        <div class="actions">
          <button type="button" (click)="export()">Export settings</button>
        </div>
        <div class="field">
          <label for="settings-import">Import a settings file</label>
          <input
            id="settings-import"
            type="file"
            accept=".json,application/json"
            (change)="import($any($event.target).files?.[0])"
          />
        </div>
        <p role="status" class="hint">{{ said.at('file') }}</p>
      </section>
    } @else if (failed()) {
      <p role="alert">
        <app-status kind="critical">The settings could not be read.</app-status>
        <button type="button" (click)="read()">Try again</button>
      </p>
    } @else {
      <p class="hint">Reading settings…</p>
    }
  `,
})
export class SettingsPage {
  private readonly api = inject(AdminApi);
  protected readonly ingestion = signal<Ingestion | null>(null);
  protected readonly datasets = signal('{}');
  protected readonly retention = signal(24);
  protected readonly ai = signal<Schemas['AiSettings']>({});
  protected readonly terms = signal<Schemas['WebLookupTermsBody'] | null>(null);
  protected readonly connected = signal(false);
  protected readonly failed = signal(false);
  /** Each section's message, beside its button. */
  protected readonly said = new Said();
  protected readonly hoursOf = hoursOf;
  protected readonly durationOf = durationOf;
  protected readonly boundFields = boundFields;
  protected readonly yearChoices = yearChoices;
  protected readonly yearsText = yearsText;
  protected readonly yearsHint = yearsHint;
  private readonly aiForm = viewChild(AiSettingsForm);

  /** Field errors (DSN-09): the server's limits, checked on leaving a field and on save. */
  protected readonly checks = new FieldChecks((id) => this.problem(id));
  private readonly ingestionIds = [
    'check-every',
    'years-back',
    'user-years',
    'loading-apps',
    ...boundFields.map((b) => `bound-${b.key}`),
    'dataset-settings',
  ];
  protected readonly switches: readonly { readonly key: keyof Ingestion; readonly text: string }[] =
    [
      { key: 'autoDownload', text: 'Download new releases when found' },
      { key: 'autoPublish', text: 'Publish a release that passes every check without asking' },
      { key: 'applyMappingPacks', text: 'Use mapping packs without approval' },
      { key: 'userLoads', text: 'Users may load data from the Medicare data page' },
    ];

  constructor() {
    this.read();
  }

  read(): void {
    this.failed.set(false);
    this.api.settings().subscribe({
      next: (response) => {
        this.show(response);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  protected lines(text: string): string[] {
    return text
      .split('\n')
      .map((l) => l.trim())
      .filter((l) => l.length > 0);
  }

  protected setIngestion<K extends keyof Ingestion>(key: K, value: Ingestion[K]): void {
    this.ingestion.update((i) => (i ? { ...i, [key]: value } : i));
  }

  protected setBound(key: keyof Bounds, value: number): void {
    this.ingestion.update((i) => (i ? { ...i, bounds: { ...i.bounds, [key]: value } } : i));
  }

  protected saveIngestion(): void {
    if (!this.checks.all(this.ingestionIds)) {
      return;
    }
    this.save('ingestion', {
      ...this.ingestion(),
      datasets: JSON.parse(this.datasets()) as unknown,
    });
  }

  protected saveRetention(): void {
    if (this.checks.all(['bulk-hours'])) {
      this.save('retention', { bulkJobHours: this.retention() });
    }
  }

  protected saveAi(): void {
    if (this.aiForm()?.check() !== false) {
      this.save('ai', this.ai());
    }
  }

  private problem(id: string): string | null {
    const text = typed(id);
    const bound = boundFields.find((b) => id === `bound-${b.key}`);
    if (bound !== undefined) {
      return limitProblem(settingsLimits[bound.key], text);
    }
    switch (id) {
      case 'check-every':
        return limitProblem(settingsLimits.checkEveryHours, text);
      case 'years-back':
        return limitProblem(settingsLimits.yearsBack, text);
      case 'user-years':
        return text.trim() === '' ? null : limitProblem(settingsLimits.userLoadYearsBack, text);
      case 'loading-apps':
        return objectIdsProblem(text);
      case 'bulk-hours':
        return limitProblem(settingsLimits.bulkJobHours, text);
      case 'dataset-settings':
        return datasetsProblem(text);
      default:
        return null;
    }
  }

  protected save(section: string, value: unknown): void {
    this.said.set(section, 'Saving…');
    this.api.saveSettings(section, value).subscribe({
      next: (response) => {
        this.show(response);
        this.said.set(section, 'Saved.');
      },
      error: (error: unknown) => {
        this.said.set(section, refusal(error));
      },
    });
  }

  protected export(): void {
    this.api.exportSettings().subscribe({
      next: (blob) => {
        const link = document.createElement('a');
        link.href = URL.createObjectURL(blob);
        link.download = 'breaking-b-settings.json';
        link.click();
        URL.revokeObjectURL(link.href);
      },
      error: (error: unknown) => {
        this.said.set('file', refusal(error));
      },
    });
  }

  protected import(file: File | undefined): void {
    if (!file) {
      return;
    }
    void file.text().then((text) => {
      let parsed: unknown;
      try {
        parsed = JSON.parse(text);
      } catch {
        this.said.set('file', 'The file is not a settings export.');
        return;
      }
      this.api.importSettings(parsed).subscribe({
        next: (response) => {
          this.said.set(
            'file',
            [`Imported: ${response.applied.join(', ') || 'nothing'}.`, ...response.notes].join(' '),
          );
          this.read();
        },
        error: (error: unknown) => {
          this.said.set('file', refusal(error));
        },
      });
    });
  }

  private show(response: Schemas['SettingsResponse']): void {
    const sections = response.sections as Record<string, unknown>;
    const ingestion = sections['ingestion'] as Ingestion;
    this.ingestion.set(ingestion);
    this.datasets.set(JSON.stringify(ingestion.datasets ?? {}, null, 2));
    this.retention.set((sections['retention'] as { bulkJobHours?: number }).bulkJobHours ?? 24);
    this.ai.set(sections['ai'] as Schemas['AiSettings']);
    this.terms.set(response.webLookupTerms);
    this.connected.set(response.foundryConnected);
    this.checks.clear();
    this.checks.reveal([...this.ingestionIds, 'bulk-hours']);
    setTimeout(() => this.aiForm()?.reveal());
  }
}

/** Settings of single datasets must be a JSON object of dataset IDs; the server checks each ID and value. */
function datasetsProblem(text: string): string | null {
  try {
    const value: unknown = JSON.parse(text);
    return typeof value === 'object' && value !== null && !Array.isArray(value)
      ? null
      : 'Enter a JSON object of dataset IDs, such as {"part-b-drugs": {"paused": true}}.';
  } catch {
    return 'The settings of single datasets are not valid JSON.';
  }
}
