import { Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import { durationOf, hoursOf } from './duration';

type Ingestion = Schemas['IngestionSettings'];
type Bounds = Schemas['PublicationBounds'];

const boundFields: readonly { readonly key: keyof Bounds; readonly text: string }[] = [
  { key: 'rowChangePercent', text: 'Rows added or removed, percent' },
  { key: 'extremeRatio', text: 'Extreme change, times larger or smaller' },
  { key: 'extremeShare', text: 'Amounts with an extreme change, percent' },
  { key: 'largeChangePercent', text: 'Large change, percent' },
  { key: 'largeChangeShare', text: 'Amounts with a large change, percent' },
];

/**
 * The Settings screen (ADM-01, ADM-03, ADM-09): each section saved whole and checked by the server, which audits
 * every change. Export downloads every section; import applies a file, never the CPT section.
 */
@Component({
  selector: 'app-settings-page',
  imports: [RouterLink, Status],
  styleUrl: './admin.scss',
  template: `
    <h1>Settings</h1>
    <p role="status" class="hint">{{ notice() }}</p>
    @if (ingestion(); as i) {
      <section aria-labelledby="settings-ingestion">
        <h2 id="settings-ingestion">Data updates</h2>
        <div class="field">
          <label for="check-every">Check each dataset every, in hours (1 to 744)</label>
          <input
            id="check-every"
            type="number"
            min="1"
            max="744"
            [value]="hoursOf(i.checkEvery)"
            (input)="setIngestion('checkEvery', durationOf(+$any($event.target).value))"
          />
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
          <input
            id="years-back"
            type="number"
            min="0"
            [value]="i.yearsBack ?? 0"
            (input)="setIngestion('yearsBack', +$any($event.target).value)"
          />
        </div>
        <div class="field">
          <label for="user-years">How many years back users may load (empty: no limit)</label>
          <input
            id="user-years"
            type="number"
            min="0"
            [value]="i.userLoadYearsBack ?? ''"
            (input)="
              setIngestion(
                'userLoadYearsBack',
                $any($event.target).value === '' ? null : +$any($event.target).value
              )
            "
          />
        </div>
        <div class="field">
          <label for="loading-apps">Applications that may load data, one object ID per line</label>
          <textarea
            id="loading-apps"
            rows="3"
            [value]="(i.loadingApplications ?? []).join('\\n')"
            (input)="setIngestion('loadingApplications', lines($any($event.target).value))"
          ></textarea>
        </div>
        <fieldset>
          <legend>Publish by itself only within</legend>
          @for (b of boundFields; track b.key) {
            <div class="field">
              <label [for]="'bound-' + b.key">{{ b.text }}</label>
              <input
                type="number"
                step="any"
                [id]="'bound-' + b.key"
                [value]="i.bounds?.[b.key] ?? ''"
                (input)="setBound(b.key, +$any($event.target).value)"
              />
            </div>
          }
        </fieldset>
        <div class="field">
          <label for="dataset-settings">Settings of single datasets, as JSON</label>
          <textarea
            id="dataset-settings"
            rows="6"
            [value]="datasets()"
            (input)="datasets.set($any($event.target).value)"
          ></textarea>
        </div>
        <button type="button" class="primary" (click)="saveIngestion()">Save data updates</button>
      </section>

      <section aria-labelledby="settings-retention">
        <h2 id="settings-retention">Bulk jobs</h2>
        <div class="field">
          <label for="bulk-hours">Keep bulk jobs and their results, in hours (1 to 720)</label>
          <input
            id="bulk-hours"
            type="number"
            min="1"
            max="720"
            [value]="retention()"
            (input)="retention.set(+$any($event.target).value)"
          />
        </div>
        <button
          type="button"
          class="primary"
          (click)="save('retention', { bulkJobHours: retention() })"
        >
          Save bulk jobs
        </button>
      </section>

      <section aria-labelledby="settings-ai">
        <h2 id="settings-ai">AI features</h2>
        <div class="check">
          <input
            id="ai-enabled"
            type="checkbox"
            [checked]="ai().enabled === true"
            (change)="ai.set({ ...ai(), enabled: $any($event.target).checked })"
          />
          <label for="ai-enabled">AI features on (needs a connected Foundry resource)</label>
        </div>
        <div class="check">
          <input id="ai-web" type="checkbox" disabled [checked]="false" />
          <label for="ai-web">Web lookup of missing codes and published rates</label>
        </div>
        <p class="hint">
          Not available in this version. It will come with the terms its search service sets for
          your data and its cost, shown here before you turn it on.
        </p>
        <button type="button" class="primary" (click)="save('ai', ai())">Save AI features</button>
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
  protected readonly failed = signal(false);
  protected readonly notice = signal('');
  protected readonly hoursOf = hoursOf;
  protected readonly durationOf = durationOf;
  protected readonly boundFields = boundFields;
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
    let datasets: unknown;
    try {
      datasets = JSON.parse(this.datasets());
    } catch {
      this.notice.set('The settings of single datasets are not valid JSON.');
      return;
    }
    this.save('ingestion', { ...this.ingestion(), datasets });
  }

  protected save(section: string, value: unknown): void {
    this.notice.set('');
    this.api.saveSettings(section, value).subscribe({
      next: (response) => {
        this.show(response);
        this.notice.set('Saved.');
      },
      error: (error: unknown) => {
        this.notice.set(refusal(error));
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
        this.notice.set(refusal(error));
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
        this.notice.set('The file is not a settings export.');
        return;
      }
      this.api.importSettings(parsed).subscribe({
        next: (response) => {
          this.notice.set(
            [`Imported: ${response.applied.join(', ') || 'nothing'}.`, ...response.notes].join(' '),
          );
          this.read();
        },
        error: (error: unknown) => {
          this.notice.set(refusal(error));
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
  }
}
