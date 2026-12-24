import { Component, computed, inject, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { Fold } from '../shared/fold';
import { ReadFailed } from '../shared/read-failed';
import { AdminApi, refusal } from './admin-api';
import { AiSettingsForm } from './ai-settings';
import { durationOf, hoursOf } from './duration';
import { Leave } from './leave';
import { FieldChecks, limitProblem, objectIdsProblem, typed } from '../shared/field-checks';
import { afterLayout, bringIntoView, uncover } from '../shared/bring-into-view';
import { focusable } from '../shared/focus-later';
import { Status } from '../shared/status';
import type { StatusKind } from '../shared/status';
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

type Row = 'updates' | 'more' | 'jobs' | 'ai';

/** The rows by the heading they show. */
const rowNames: Readonly<Record<Row, string>> = {
  updates: 'Data updates',
  more: 'More data settings',
  jobs: 'Bulk jobs',
  ai: 'AI features',
};

const headingIds: Readonly<Record<Row, string>> = {
  updates: 'settings-ingestion',
  more: 'settings-more',
  jobs: 'settings-retention',
  ai: 'settings-ai',
};

/** The rows that show each section the server saves. */
const sectionRows = {
  ingestion: ['updates', 'more'],
  retention: ['jobs'],
  ai: ['ai'],
} as const satisfies Readonly<Record<string, readonly Row[]>>;

type Section = keyof typeof sectionRows;
const sections = Object.keys(sectionRows) as Section[];

const names = (rows: readonly Row[]): string =>
  new Intl.ListFormat('en-US').format(rows.map((r) => rowNames[r]));

/** The settings as the server last gave them. */
interface Saved {
  readonly ingestion: Ingestion;
  readonly hours: number;
  readonly ai: Schemas['AiSettings'];
}

/**
 * The Settings screen (ADM-01, ADM-03, ADM-09): one button saves every section that changed, each whole and checked by
 * the server, which audits every change. Each part is a row that shows what is saved now, and whether it holds a change
 * that is not, and opens to change it. Export downloads every section; import applies a file, never the CPT section.
 */
@Component({
  selector: 'app-settings-page',
  imports: [AiSettingsForm, Fold, Leave, ReadFailed, RouterLink, Status],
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
          {{ updatesText() }}
          @if (unsaved('updates'); as note) {
            <span class="line"
              ><app-status [kind]="note.kind">{{ note.text }}</app-status></span
            >
          }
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
        <ng-container answer>
          How far back users may load, which changes are reported, and single datasets. Few people
          need these.
          @if (unsaved('more'); as note) {
            <span class="line"
              ><app-status [kind]="note.kind">{{ note.text }}</app-status></span
            >
          }
        </ng-container>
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
          {{ jobsText() }}
          @if (unsaved('jobs'); as note) {
            <span class="line"
              ><app-status [kind]="note.kind">{{ note.text }}</app-status></span
            >
          }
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
          @if (unsaved('ai'); as note) {
            <span class="line"
              ><app-status [kind]="note.kind">{{ note.text }}</app-status></span
            >
          }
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
            (change)="choose($any($event.target))"
          />
        </div>
        <p id="settings-file-said" role="status" class="hint">{{ fileSaid() }}</p>
      </app-fold>
      <!-- One button for the whole screen, in view wherever the change was made. -->
      <div class="save-bar">
        <button type="button" class="primary" [attr.aria-disabled]="saving()" (click)="saveAll()">
          Save changes
        </button>
        <p id="settings-said" role="status">{{ barText() }}</p>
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
    <app-leave [unsaved]="unsavedNames()" />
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
  /** What became of a file exported or imported. */
  protected readonly fileSaid = signal('');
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
  /** The fields of each row but the AI form's, which checks its own. */
  private readonly rowIds: Readonly<Record<Row, readonly string[]>> = {
    updates: ['check-every', 'years-back'],
    more: advancedIds,
    jobs: ['bulk-hours'],
    ai: [],
  };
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

  /** The settings as last read or saved: what a row says is set. */
  private readonly saved = signal<Saved | null>(null);
  /** Each row's fields as last read or saved, to tell what changed. */
  private readonly loaded = signal<Readonly<Partial<Record<Row, string>>>>({});
  protected readonly saving = signal(false);

  private readonly current = computed((): Readonly<Record<Row, string>> => {
    const i = this.ingestion();
    return {
      updates: JSON.stringify([
        i?.checkEvery,
        i?.yearsBack,
        ...this.switches.map((s) => i?.[s.key]),
      ]),
      more: JSON.stringify([
        i?.userLoadYearsBack ?? null,
        i?.loadingApplications ?? [],
        i?.bounds,
        this.datasets(),
      ]),
      jobs: JSON.stringify(this.retention()),
      ai: JSON.stringify(this.ai()),
    };
  });
  private readonly changedRows = computed(() =>
    (Object.keys(rowNames) as Row[]).filter((r) => this.loaded()[r] !== this.current()[r]),
  );
  /** The sections changed since they were read or saved. */
  protected readonly changed = computed(() =>
    sections.filter((s) => sectionRows[s].some((r) => this.changedRows().includes(r))),
  );

  protected readonly unsavedNames = computed(() => this.changedRows().map((r) => rowNames[r]));
  readonly leave = viewChild.required(Leave);

  /** What the last press of Save came to, and what the fields held then. */
  private readonly result = signal<{ readonly text: string; readonly of: string } | null>(null);
  /** Beside Save: what the last press came to, until something is typed after it; then whether a change waits. */
  protected readonly barText = computed(() => {
    const result = this.result();
    return result !== null && result.of === JSON.stringify(this.current())
      ? result.text
      : this.changed().length > 0
        ? 'Not saved yet'
        : '';
  });

  private say(text: string): void {
    this.result.set({ text, of: JSON.stringify(this.current()) });
  }

  /** What a closed row adds to its answer while it holds a change that is not saved. An open one shows its fields. */
  protected unsaved(row: Row): { readonly kind: StatusKind; readonly text: string } | null {
    if (this.open[row]() || !this.changedRows().includes(row)) {
      return null;
    }
    const wrong = row === 'ai' ? this.aiForm()?.wrong() : this.checks.any(this.rowIds[row]);
    return wrong === true
      ? { kind: 'caution', text: 'Not saved: a field needs fixing' }
      : { kind: 'info', text: 'Changed, not saved yet' };
  }

  protected readonly updatesText = computed(() => {
    const ingestion = this.saved()?.ingestion;
    const hours = hoursOf(ingestion?.checkEvery);
    const every = hours === 1 ? 'hour' : `${String(hours)} hours`;
    return `Checks Medicare every ${every}. Earlier years: ${yearsText(Number(ingestion?.yearsBack ?? 0)).toLowerCase()}.`;
  });

  protected readonly jobsText = computed(() => {
    const hours = this.saved()?.hours ?? 0;
    return `Kept for ${String(hours)} ${hours === 1 ? 'hour' : 'hours'}, with their results.`;
  });

  protected readonly aiText = computed(() => {
    const ai = this.saved()?.ai;
    return ai?.enabled !== true
      ? 'Off. Pricing and search work without them.'
      : `On; web lookup ${ai.webLookup === true ? 'on' : 'off'}.`;
  });

  /** Opens each of these rows that holds a field to fix, before its error shows and takes focus; gives the rows. */
  private openWrong(rows: readonly Row[]): Row[] {
    const wrong = rows.filter((r) =>
      r === 'ai'
        ? this.aiForm()?.wouldRefuse() === true
        : this.rowIds[r].some((id) => this.problem(id) !== null),
    );
    for (const row of wrong) {
      this.open[row].set(true);
    }
    return wrong;
  }

  /**
   * Saves every section that changed, each whole and on its own, as the server checks and audits them. One that is
   * refused keeps what was typed and says why, in its row, which opens; the others are saved.
   */
  protected async saveAll(): Promise<void> {
    if (this.saving()) {
      return;
    }
    const wrong = this.openWrong(Object.keys(rowNames) as Row[]);
    if (!this.checks.all(Object.values(this.rowIds).flat()) || this.aiForm()?.check() === false) {
      this.say(`Not saved: fix the field marked under ${names(wrong)}.`);
      return;
    }
    const changed = this.changed();
    if (changed.length === 0) {
      this.say('Nothing has changed.');
      return;
    }
    const values: Readonly<Record<Section, unknown>> = {
      ingestion: { ...this.ingestion(), datasets: JSON.parse(this.datasets()) as unknown },
      retention: { bulkJobHours: this.retention() },
      ai: this.ai(),
    };
    // A section with two rows is saved whole, but only the rows with a change can hold what the server refuses.
    const touched = (section: Section): Row[] =>
      sectionRows[section].filter((r) => this.changedRows().includes(r));
    const rowsOf = new Map(changed.map((section) => [section, touched(section)]));
    this.saving.set(true);
    this.say('Saving…');
    const saved: Section[] = [];
    const refused: string[] = [];
    let last: Schemas['SettingsResponse'] | null = null;
    for (const section of changed) {
      const rows = rowsOf.get(section) ?? [];
      try {
        last = await firstValueFrom(this.api.saveSettings(section, values[section]));
        saved.push(section);
      } catch (error) {
        refused.push(`${names(rows)}: ${refusal(error)}`);
        for (const row of rows) {
          this.open[row].set(true);
        }
      }
    }
    this.saving.set(false);
    if (last) {
      this.show(last, saved);
    }
    const done = names(saved.flatMap((s) => rowsOf.get(s) ?? []));
    this.say(
      refused.length === 0
        ? 'Saved.'
        : `${saved.length > 0 ? `Saved: ${done}. ` : ''}Not saved: ${refused.join(' ')}`,
    );
    // The server names no field, so the first row it refused comes into view, and the reason with it.
    const first = changed.find((s) => !saved.includes(s));
    const row = first && rowsOf.get(first)?.[0];
    if (row) {
      afterLayout(() => {
        const heading = document.getElementById(headingIds[row]);
        bringIntoView(heading && focusable(heading));
      });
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
        this.sayFile(refusal(error));
      },
    });
  }

  /** Takes the chosen file and empties the box, so the same file, corrected, can be chosen again. */
  protected choose(box: HTMLInputElement): void {
    const file = box.files?.[0];
    if (file) {
      this.import(file);
      box.value = '';
    }
  }

  private import(file: File): void {
    void file.text().then((text) => {
      let parsed: unknown;
      try {
        parsed = JSON.parse(text);
      } catch {
        this.sayFile('The file is not a settings export.');
        return;
      }
      this.api.importSettings(parsed).subscribe({
        next: (response) => {
          const applied = sections.filter((s) => response.applied.includes(s));
          const said = [
            ...applied.flatMap((s) => sectionRows[s].map((r) => rowNames[r])),
            ...(response.applied.includes('cpt') ? ['Where CPT codes show'] : []),
          ];
          this.sayFile([`Imported: ${said.join(', ') || 'nothing'}.`, ...response.notes].join(' '));
          // What is typed in the other rows, and not saved, stays.
          this.api.settings().subscribe((settings) => {
            this.show(settings, applied);
          });
        },
        error: (error: unknown) => {
          this.sayFile(refusal(error));
        },
      });
    });
  }

  /** Says what became of a file, above the bar with Save, which would otherwise cover it. */
  private sayFile(text: string): void {
    this.fileSaid.set(text);
    afterLayout(() => {
      uncover(document.getElementById('settings-file-said'));
    });
  }

  /** Shows these sections as the server gave them; the others keep what is typed. */
  private show(response: Schemas['SettingsResponse'], shown: readonly Section[] = sections): void {
    const from = response.sections as Record<string, unknown>;
    const fresh: Saved = {
      ingestion: from['ingestion'] as Ingestion,
      hours: (from['retention'] as { bulkJobHours?: number }).bulkJobHours ?? 24,
      ai: from['ai'] as Schemas['AiSettings'],
    };
    this.saved.set(fresh);
    if (shown.includes('ingestion')) {
      this.ingestion.set(fresh.ingestion);
      this.datasets.set(JSON.stringify(fresh.ingestion.datasets ?? {}, null, 2));
    }
    if (shown.includes('retention')) {
      this.retention.set(fresh.hours);
    }
    if (shown.includes('ai')) {
      this.ai.set(fresh.ai);
    }
    this.terms.set(response.webLookupTerms);
    this.connected.set(response.foundryConnected);
    const rows = shown.flatMap((s): readonly Row[] => sectionRows[s]);
    this.loaded.update((l) => ({
      ...l,
      ...Object.fromEntries(rows.map((r) => [r, this.current()[r]])),
    }));
    this.checks.reveal(rows.flatMap((r) => this.rowIds[r]));
    setTimeout(() => {
      this.openWrong(rows);
      if (rows.includes('ai')) {
        this.aiForm()?.reveal();
      }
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
