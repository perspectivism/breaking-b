import { Component, computed, inject, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { Fold } from '../shared/fold';
import { ReadFailed } from '../shared/read-failed';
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

/** The fields under More data settings. */
const advancedIds = [
  'user-years',
  'loading-apps',
  ...boundFields.map((b) => `bound-${b.key}`),
  'dataset-settings',
];

const sectionNames: Readonly<Partial<Record<string, string>>> = {
  ai: 'AI features',
  ingestion: 'Data updates',
  retention: 'Bulk jobs',
};

/**
 * The Settings screen (ADM-01, ADM-03, ADM-09): one button saves every section that changed, each whole and checked by
 * the server, which audits every change. Each part is a row that shows what is set now and opens to change it. Export downloads every section; import applies a file, never the CPT section.
 */
@Component({
  selector: 'app-settings-page',
  imports: [AiSettingsForm, Fold, ReadFailed, RouterLink],
  styleUrl: './admin.scss',
  styles: `
    // The screen's one button, along the bottom of the window while the settings scroll (DSN-02).
    .save-bar {
      position: sticky;
      z-index: 1;
      bottom: var(--space-2);
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2) var(--space-4);
      align-items: center;
      padding: var(--space-3) var(--space-4);
      border-radius: var(--radius-card);
      background: var(--color-surface);
      box-shadow: var(--shadow-raised);

      p {
        margin: 0;
      }
    }
  `,
  template: `
    <h1 id="settings-title" tabindex="-1">Settings</h1>
    <p class="intro">
      How often Breaking B checks Medicare for new files, how many years it loads, how long it keeps
      bulk jobs, and whether AI features are on. The defaults work without any change. Open a row to
      change it, then choose Save changes.
    </p>
    <p class="hint">
      Where CPT codes show is set on the <a routerLink="/admin/cpt">CPT content page</a>, under a
      license.
    </p>
    @if (ingestion(); as i) {
      <app-fold name="settings-ingestion" heading="Data updates" [(open)]="open.updates">
        <ng-container answer>
          Checks Medicare every {{ hours(i) }}. Earlier years:
          {{ yearsText(+(i.yearsBack ?? 0)).toLowerCase() }}.
        </ng-container>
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
          <p id="years-back-hint" class="hint">{{ yearsHint(+(i.yearsBack ?? 0)) }}</p>
          @if (checks.error('years-back'); as message) {
            <p class="error" id="years-back-error">{{ message }}</p>
          }
        </div>
      </app-fold>

      <app-fold name="settings-more" heading="More data settings" [(open)]="open.more">
        <ng-container answer
          >How far back users may load, which changes are reported, and single datasets. Few people
          need these.</ng-container
        >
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
          <label for="dataset-settings">Settings of single datasets, as JSON (for support)</label>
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
      </app-fold>

      <app-fold name="settings-retention" heading="Bulk jobs" [(open)]="open.jobs">
        <ng-container answer>
          Kept for {{ retention() }} {{ retention() === 1 ? 'hour' : 'hours' }}, with their results.
        </ng-container>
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
      </app-fold>

      <app-fold name="settings-ai" heading="AI features" [(open)]="open.ai">
        <ng-container answer>
          {{ aiText() }}
        </ng-container>
        @if (terms(); as t) {
          <app-ai-settings [(value)]="ai" [terms]="t" [connected]="connected()" />
        }
      </app-fold>

      <app-fold name="settings-file" heading="Export and import">
        <ng-container answer>Copies the settings to a file, or takes them from one.</ng-container>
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
      </app-fold>
      <!-- One button for the whole screen, in view wherever the change was made. -->
      <div class="save-bar">
        <button type="button" class="primary" [attr.aria-disabled]="saving()" (click)="saveAll()">
          Save changes
        </button>
        <p role="status">{{ said.at('all') || (changed().length > 0 ? 'Not saved yet' : '') }}</p>
      </div>
    } @else if (failed()) {
      <app-read-failed
        text="The settings could not be read."
        heading="settings-title"
        (again)="read()"
      />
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
  /** Which rows are open: as the Admin leaves them, and one that holds a field to fix. */
  protected readonly open = {
    updates: signal(false),
    more: signal(false),
    jobs: signal(false),
    ai: signal(false),
  };
  protected readonly durationOf = durationOf;
  protected readonly boundFields = boundFields;
  protected readonly yearChoices = yearChoices;
  protected readonly yearsText = yearsText;
  protected readonly yearsHint = yearsHint;
  private readonly aiForm = viewChild(AiSettingsForm);

  /** Field errors (DSN-09): the server's limits, checked on leaving a field and on save. */
  protected readonly checks = new FieldChecks((id) => this.problem(id));
  private readonly ingestionIds = ['check-every', 'years-back', ...advancedIds];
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

  /** Each section as the server last gave it, to tell what changed. */
  private readonly loaded = signal<Readonly<Record<string, string>>>({});
  protected readonly saving = signal(false);

  private readonly current = computed((): Readonly<Record<string, string>> => ({
    ingestion: JSON.stringify([this.ingestion(), this.datasets()]),
    retention: JSON.stringify(this.retention()),
    ai: JSON.stringify(this.ai()),
  }));
  /** The sections changed since they were read or saved. */
  protected readonly changed = computed(() =>
    Object.entries(this.current())
      .filter(([section, value]) => this.loaded()[section] !== value)
      .map(([section]) => section),
  );

  /** The time between checks, as a row says it. */
  protected hours(ingestion: Ingestion): string {
    const hours = hoursOf(ingestion.checkEvery);
    return hours === 1 ? 'hour' : `${String(hours)} hours`;
  }

  /** Whether AI is on, as a row says it. */
  protected readonly aiText = computed(() =>
    this.ai().enabled !== true
      ? 'Off. Pricing and search work without them.'
      : `On; web lookup ${this.ai().webLookup === true ? 'on' : 'off'}.`,
  );

  /** Opens each row that holds a field to fix, before its error shows and takes focus. */
  private openWrong(): void {
    const wrong = (ids: readonly string[]) => ids.some((id) => this.problem(id) !== null);
    if (wrong(['check-every', 'years-back'])) {
      this.open.updates.set(true);
    }
    if (wrong(advancedIds)) {
      this.open.more.set(true);
    }
    if (wrong(['bulk-hours'])) {
      this.open.jobs.set(true);
    }
    if (this.aiForm()?.wouldRefuse() === true) {
      this.open.ai.set(true);
    }
  }

  /**
   * Saves every section that changed, each whole and on its own, as the server checks and audits them. One that is
   * refused keeps what was typed and says why; the others are saved.
   */
  protected async saveAll(): Promise<void> {
    if (this.saving()) {
      return;
    }
    this.openWrong();
    if (
      !this.checks.all([...this.ingestionIds, 'bulk-hours']) ||
      this.aiForm()?.check() === false
    ) {
      this.said.set('all', 'Not saved: a field above needs fixing.');
      return;
    }
    const changed = this.changed();
    if (changed.length === 0) {
      this.said.set('all', 'Nothing has changed.');
      return;
    }
    const values: Readonly<Record<string, unknown>> = {
      ingestion: { ...this.ingestion(), datasets: JSON.parse(this.datasets()) as unknown },
      retention: { bulkJobHours: this.retention() },
      ai: this.ai(),
    };
    this.saving.set(true);
    this.said.set('all', 'Saving…');
    const saved: string[] = [];
    const refused: string[] = [];
    let last: Schemas['SettingsResponse'] | null = null;
    for (const section of changed) {
      try {
        last = await firstValueFrom(this.api.saveSettings(section, values[section]));
        this.loaded.update((l) => ({ ...l, [section]: this.current()[section] }));
        saved.push(sectionNames[section] ?? section);
      } catch (error) {
        refused.push(`${sectionNames[section] ?? section}: ${refusal(error)}`);
      }
    }
    this.saving.set(false);
    if (refused.length > 0) {
      this.said.set(
        'all',
        `${saved.length > 0 ? `Saved: ${saved.join(', ')}. ` : ''}Not saved: ${refused.join(' ')}`,
      );
      return;
    }
    if (last) {
      this.show(last);
    }
    this.said.set('all', 'Saved.');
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
    this.loaded.set(this.current());
    this.checks.clear();
    this.checks.reveal([...this.ingestionIds, 'bulk-hours']);
    setTimeout(() => {
      this.openWrong();
      this.aiForm()?.reveal();
    });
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
