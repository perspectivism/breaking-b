import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { Status, type StatusKind } from '../shared/status';
import { AdminApi, refusal } from './admin-api';

type Release = Schemas['AdminRelease'];

/** A held release's layout change, as ingestion records it (ING-14): the columns that went and came, with samples. */
interface LayoutDiff {
  readonly missing: readonly string[];
  readonly unexpected: readonly string[];
  readonly samples: Readonly<Record<string, readonly string[]>>;
  /** For a missing column, the type the mapping expects; for a new one, what its samples look like. */
  readonly types: Readonly<Record<string, string>>;
}

/** Columns with their types, as "GPCI (number)"; "none" when there are none. */
export function columnsText(
  columns: readonly string[],
  types: Readonly<Record<string, string>>,
): string {
  return columns.length === 0
    ? 'none'
    : columns.map((c) => (c in types ? `${c} (${types[c]})` : c)).join(', ');
}

function layoutDiff(value: unknown): LayoutDiff | null {
  if (typeof value !== 'object' || value === null) {
    return null;
  }
  const diff = value as Partial<LayoutDiff>;
  return {
    missing: Array.isArray(diff.missing) ? diff.missing : [],
    unexpected: Array.isArray(diff.unexpected) ? diff.unexpected : [],
    samples: diff.samples ?? {},
    types: diff.types ?? {},
  };
}

const statusKinds: Readonly<Partial<Record<string, StatusKind>>> = {
  held: 'caution',
  published: 'neutral',
  rejected: 'muted',
  rolled_back: 'muted',
};

const statusNames: Readonly<Partial<Record<string, string>>> = {
  held: 'Held',
  published: 'Published',
  rejected: 'Rejected',
  rolled_back: 'Rolled back',
};

const reasons: Readonly<Partial<Record<string, string>>> = {
  approval: 'Waits for approval',
  error: 'Failed unexpectedly',
  file: 'The file could not be used',
  layout: 'The file’s layout changed',
  license: 'Waits for acceptance of CMS’s license text',
  link: 'The link could not be read',
  terms: 'The source’s terms changed or are not verified',
  validation: 'A check failed',
};

/**
 * The Releases screen (ADM-04, ADM-05): every release with its state; a held one with why, its checks and its
 * layout change; each measurement of change with its severity (ING-13, ADR 0060). Approve, reject, retry, keep and
 * roll back are queued for ingestion, which checks each again, and so is a CMS file an Admin supplies for a held
 * release that has none (ING-21).
 */
@Component({
  selector: 'app-releases-page',
  imports: [RouterLink, Status],
  styleUrl: './admin.scss',
  template: `
    <h1>Releases</h1>
    <p>
      Decisions are carried out by ingestion when it next runs. An approval names the file and step
      you reviewed, so a release that changed since is not approved unseen.
    </p>
    <div class="field">
      <label for="release-status">Show</label>
      <select id="release-status" (change)="show($any($event.target).value)">
        <option value="held" [selected]="filter() === 'held'">Held</option>
        <option value="published" [selected]="filter() === 'published'">Published</option>
        <option value="findings" [selected]="filter() === 'findings'">With findings</option>
        <option value="" [selected]="filter() === ''">All</option>
      </select>
    </div>
    <p role="status" class="hint">{{ notice() }}</p>
    @if (releases(); as list) {
      @for (r of list; track r.id) {
        <section class="card" [attr.aria-labelledby]="'release-' + r.id">
          <h2 [id]="'release-' + r.id">{{ r.datasetTitle }}: {{ r.name }}</h2>
          <p>
            <app-status [kind]="statusKinds[r.status] ?? 'info'">{{
              (statusNames[r.status] ?? r.status) + (r.heldReason ? ':' : '')
            }}</app-status>
            @if (r.heldReason) {
              {{ reasons[r.heldReason] ?? r.heldReason }}
            }
            @if (r.from) {
              · Dates of service {{ r.from }} to {{ r.to ?? 'open' }}
            }
            @if (r.pending) {
              · <strong>{{ r.pending }}</strong> waits for ingestion
            }
          </p>
          @if (r.checks.length > 0) {
            <h3>Checks</h3>
            <ul>
              @for (c of r.checks; track c.name) {
                <li>
                  <app-status [kind]="checkKind(c)">{{ checkLabel(c) }}:</app-status>
                  {{ c.detail }}
                </li>
              }
            </ul>
          }
          @if (diff(r); as d) {
            <h3>Layout change</h3>
            <p>
              Columns gone: {{ columnsText(d.missing, d.types) }}. New columns:
              {{ columnsText(d.unexpected, d.types) }}.
            </p>
            @for (column of sampleColumns(d); track column) {
              <p class="mono">{{ column }}: {{ d.samples[column]?.join(', ') }}</p>
            }
            <p class="hint">
              Fix the mapping on the Sources screen; the next check reads this release with it.
            </p>
          }
          @if (r.sha256) {
            <p class="hint mono">File SHA-256 {{ r.sha256 }}</p>
          } @else if (r.status === 'held' && beforeFile.has(r.heldReason ?? '') && !r.pending) {
            <h3>Supply the file</h3>
            <p class="hint">
              If Breaking B cannot download it, download it from CMS yourself and supply it here. It
              gets the same checks as a download.
            </p>
            <div class="field">
              <label [for]="'import-' + r.id">CMS file (ZIP)</label>
              <input #file type="file" accept=".zip,application/zip" [id]="'import-' + r.id" />
            </div>
            <div class="actions">
              <button type="button" (click)="supply(r, file.files?.item(0) ?? null)">
                Supply the file
              </button>
            </div>
          }
          @if (r.status === 'held' && r.heldReason === 'layout' && account.aiOn()) {
            <h3>Propose a mapping</h3>
            <p class="hint">
              Foundry reads the old and new layouts and proposes how to read the new one. The
              proposal only changes how files are read; it waits under Sources for you to approve or
              reject, after a trial on this release.
            </p>
            <div class="actions">
              <button type="button" [disabled]="proposing() === r.id" (click)="propose(r)">
                {{ proposing() === r.id ? 'Asking Foundry…' : 'Ask Foundry to propose a mapping' }}
              </button>
            </div>
            @if (proposals().get(r.id); as p) {
              <div
                class="proposal"
                role="region"
                [attr.aria-label]="'Proposed mapping for ' + r.name"
              >
                <p>
                  <app-status kind="info">AI proposal</app-status> Saved as a waiting source
                  definition and being tried on this release.
                  <a routerLink="/admin/sources">Review it under Sources</a>
                </p>
                @if (p.notes.length > 0) {
                  <p>Foundry was unsure of:</p>
                  <ul>
                    @for (note of p.notes; track $index) {
                      <li>{{ note }}</li>
                    }
                  </ul>
                }
              </div>
            }
          }
          @if (r.status === 'published' && r.findingsOpen) {
            <p class="hint">
              Critical findings wait for your decision. Keep the release if the change is what CMS
              published, or roll it back.
            </p>
          }
          <div class="actions">
            @if (r.status === 'held') {
              <button type="button" class="primary" (click)="act(r, 'approve')">Approve</button>
              <button type="button" (click)="act(r, 'reject')">Reject</button>
              <button type="button" (click)="act(r, 'retry')">Retry</button>
            }
            @if (r.status === 'published') {
              @if (r.findingsOpen) {
                <button type="button" class="primary" (click)="act(r, 'keep')">Keep</button>
              }
              <button type="button" (click)="act(r, 'roll_back')">Roll back</button>
            }
          </div>
        </section>
      } @empty {
        <p class="hint">No releases to show.</p>
      }
    } @else if (failed()) {
      <p role="alert">
        <app-status kind="critical">The releases could not be read.</app-status>
        <button type="button" (click)="read()">Try again</button>
      </p>
    } @else {
      <p class="hint">Reading releases…</p>
    }
  `,
})
export class ReleasesPage {
  private readonly api = inject(AdminApi);
  protected readonly releases = signal<readonly Release[] | null>(null);
  protected readonly failed = signal(false);
  protected readonly filter = signal(
    inject(ActivatedRoute).snapshot.queryParamMap.get('show') === 'findings' ? 'findings' : 'held',
  );
  protected readonly notice = signal('');
  protected readonly statusKinds = statusKinds;
  protected readonly statusNames = statusNames;

  /** A check's recorded name, as a label, with the severity of a critical or warning finding. */
  protected checkLabel(check: Schemas['ReleaseCheck']): string {
    const name = check.name.charAt(0).toUpperCase() + check.name.slice(1);
    return check.severity === 'critical' || check.severity === 'warning'
      ? `${name} (${check.severity})`
      : name;
  }

  /** A failed check holds the release; a finding is critical, a warning, or for information only. */
  protected checkKind(check: Schemas['ReleaseCheck']): StatusKind {
    if (!check.passed || check.severity === 'critical') {
      return 'critical';
    }
    return check.severity === 'warning' ? 'caution' : 'neutral';
  }
  protected readonly account = inject(AccountService);
  /** The release a mapping proposal is being asked for (AI-05). */
  protected readonly proposing = signal<string | null>(null);
  protected readonly proposals = signal<ReadonlyMap<string, Schemas['MappingProposalResponse']>>(
    new Map(),
  );
  protected readonly reasons = reasons;
  /** Holds that come before the file is retrieved: an Admin may supply it (ING-21). */
  protected readonly beforeFile: ReadonlySet<string> = new Set(['file', 'link']);

  constructor() {
    this.read();
  }

  read(): void {
    this.failed.set(false);
    const filter = this.filter();
    this.api
      .releases(filter === 'findings' ? undefined : filter || undefined, filter === 'findings')
      .subscribe({
        next: (response) => {
          this.releases.set(response.releases);
        },
        error: () => {
          this.failed.set(true);
        },
      });
  }

  protected show(status: string): void {
    this.filter.set(status);
    this.releases.set(null);
    this.read();
  }

  protected readonly columnsText = columnsText;

  protected diff(release: Release): LayoutDiff | null {
    return layoutDiff(release.layoutDiff);
  }

  protected sampleColumns(diff: LayoutDiff): string[] {
    return Object.keys(diff.samples).sort();
  }

  protected supply(release: Release, file: File | null): void {
    if (file === null) {
      this.notice.set(`${release.name}: choose the file first.`);
      return;
    }
    this.api.supply(release.id, file).subscribe({
      next: (response) => {
        this.notice.set(`${release.name}: ${response.detail}`);
        this.read();
      },
      error: (error: unknown) => {
        this.notice.set(refusal(error));
      },
    });
  }

  protected propose(release: Release): void {
    this.proposing.set(release.id);
    this.api.proposeMapping(release.id).subscribe({
      next: (proposal) => {
        this.proposing.set(null);
        this.proposals.update((all) => new Map(all).set(release.id, proposal));
      },
      error: (error: unknown) => {
        this.proposing.set(null);
        this.notice.set(`${release.name}: ${refusal(error)}`);
      },
    });
  }

  protected act(
    release: Release,
    action: 'approve' | 'keep' | 'reject' | 'retry' | 'roll_back',
  ): void {
    const body: Schemas['CommandBody'] =
      action === 'approve'
        ? { action, sha256: release.sha256, reviewedEvent: release.lastEvent }
        : { action, sha256: null, reviewedEvent: null };
    this.api.command(release.id, body).subscribe({
      next: (response) => {
        this.notice.set(`${release.name}: ${response.detail}`);
        this.read();
      },
      error: (error: unknown) => {
        this.notice.set(refusal(error));
      },
    });
  }
}
