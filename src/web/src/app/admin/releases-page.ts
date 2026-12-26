import {
  Component,
  DestroyRef,
  ElementRef,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { afterLayout, uncover } from '../shared/bring-into-view';
import { focusLater } from '../shared/focus-later';
import { AccountService } from '../core/account';
import { Fold } from '../shared/fold';
import { Late } from './late';
import { ReadFailed } from '../shared/read-failed';
import { Status, type StatusKind } from '../shared/status';
import { dollars } from '../results/view';
import { AdminApi, refusal } from './admin-api';

type Release = Schemas['AdminRelease'];

type Action = 'approve' | 'keep' | 'reject' | 'retry' | 'roll_back';

/** The decisions that cannot be taken back, so each is confirmed with what it does. */
type Final = 'reject' | 'roll_back';

/** What a waiting request does, in plain words, by the action ingestion will run. */
const waiting: Readonly<Partial<Record<string, string>>> = {
  approve: 'Approval',
  import: 'The file you supplied',
  keep: 'Dismissal',
  load: 'Loading',
  reject: 'Rejection',
  retry: 'Another try',
  roll_back: 'Rollback',
};

const whole = new Intl.NumberFormat('en-US');

/** "Rejection waits for the next data check." */
export function waitingText(action: string): string {
  return `${waiting[action] ?? action} waits for the next data check`;
}

/** A release's dates of service; one in use until the next has no last day, or one in the year 9999. */
export function datesText(from: string, to: string | null | undefined): string {
  return to && to < '9999' ? `${from} to ${to}` : `${from} and later`;
}

/** What rejecting or rolling back a release does, said before it is asked for. */
export function consequence(action: Final, release: Pick<Release, 'from' | 'to'>): string {
  if (action === 'reject') {
    return 'Breaking B will never price from this release. Prices keep using the releases already in use.';
  }
  const dates = release.from
    ? `Dates of service ${datesText(release.from, release.to)}`
    : 'Its dates of service';
  return `Breaking B stops pricing from this release. ${dates} use the release before it, or cannot be priced if there is none.`;
}

/** A held release's layout change, as ingestion records it (ING-14): the columns that went and came, with samples. */
interface LayoutDiff {
  readonly missing: readonly string[];
  readonly unexpected: readonly string[];
  readonly samples: Readonly<Record<string, readonly string[]>>;
  /** For a missing column, the type the mapping expects; for a new one, what its samples look like. */
  readonly types: Readonly<Record<string, string>>;
}

const measures: Readonly<Partial<Record<string, string>>> = {
  amounts: 'Amounts changed',
  change: 'Change',
  dates: 'Dates covered',
  'extreme amounts': 'Amounts changed many times over',
  formula: 'Amounts match Medicare’s formula',
  rows: 'Rows added and removed',
};

/** A check's recorded name in words: "ipps_outmigration: rows" is "Rows added and removed, ipps outmigration". */
export function checkName(name: string): string {
  const at = name.indexOf(': ');
  const [first, second] = at < 0 ? [name, null] : [name.slice(0, at), name.slice(at + 2)];
  const measure = measures[second ?? first];
  if (measure === undefined) {
    return name.charAt(0).toUpperCase() + name.slice(1);
  }
  return second === null ? measure : `${measure}, ${first.replaceAll('_', ' ')}`;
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

/** The holds ingestion carries out an approval for; for the others, approving changes nothing. */
const approvable: ReadonlySet<string> = new Set(['approval', 'validation']);

/** How often the page reads the releases again while ingestion has something to do, in milliseconds. */
const recheckEvery = 5000;

/** How long it keeps reading them again after the last action, in milliseconds. */
const recheckFor = 15 * 60 * 1000;

/** What a row says once its action is on its way. */
const updates = 'This page updates when it is done.';

const reasons: Readonly<Partial<Record<string, string>>> = {
  approval: 'Waits for approval',
  error: 'Failed unexpectedly',
  file: 'The file was downloaded but could not be read',
  layout: 'The file’s layout changed',
  license: 'Waits for acceptance of CMS’s license text',
  link: 'The link could not be read',
  terms: 'The source’s terms changed or are not verified',
  validation: 'A check failed',
};

type Held = Pick<Release, 'heldReason' | 'sha256' | 'status'> &
  Partial<Pick<Release, 'heldDetail'>>;

/** What an action came to, for the card it was asked in. */
const outcomes: Readonly<Partial<Record<string, string>>> = {
  approve: 'Approved: prices use it now.',
  keep: 'Dismissed. You can still roll it back.',
  reject: 'Rejected: prices never use it.',
  roll_back: 'Rolled back: prices no longer use it.',
};

/** A release that left the list once ingestion did what was asked of it here, and the row it stood after. */
export interface Kept {
  readonly release: Release;
  readonly after: string | null;
}

/** The list with the rows kept in it, each where it stood, so nothing moves or goes under a person's hands. */
export function withKept(list: readonly Release[], kept: readonly Kept[]): readonly Release[] {
  const rows = [...list];
  for (const { release, after } of kept) {
    if (!rows.some((r) => r.id === release.id)) {
      rows.splice(rows.findIndex((r) => r.id === after) + 1, 0, release);
    }
  }
  return rows;
}

/** The kind of problem: a file never retrieved is a download that failed, not a file that cannot be used. */
export function heldWhy(release: Held): string {
  const reason = release.heldReason ?? '';
  return reason === 'file' && release.sha256 === null
    ? 'The file could not be downloaded'
    : (reasons[reason] ?? reason);
}

/** Whether a held file kept nothing for want of the CPT license. */
export function unlicensed(release: Held): boolean {
  return (
    release.status === 'held' &&
    release.heldReason === 'file' &&
    release.heldDetail?.includes('no rows that are kept without a license') === true
  );
}

/** What went wrong with a held file, in plain words where ingestion's own are technical. */
export function heldDetail(detail: string): string {
  if (detail.includes('no rows that are kept without a license')) {
    return 'Every row of this file is a CPT code, and no license covered it when Breaking B read it, so nothing was kept.';
  }
  if (detail.includes('has no file named like')) {
    return 'Medicare changed the names of the files inside this download, so Breaking B did not recognize the one it needs.';
  }
  return detail;
}

/** What happens next, or what an Admin can do, for the holds whose card offers nothing more specific. */
export function heldNext(release: Held): string {
  if (release.status !== 'held') {
    return '';
  }
  switch (release.heldReason) {
    case 'validation':
      return 'If the change below is what Medicare published, approve it. Until then, prices keep using the release before it.';
    case 'file':
      if (unlicensed(release)) {
        return 'Accept the CPT license on the Licenses page. If you have, choose Retry: Breaking B downloads the file again and keeps its rows.';
      }
      return release.sha256 === null
        ? 'Breaking B tries again at every data check. Retry asks for a try at the next one.'
        : 'Breaking B reads it again when Medicare replaces the file or an update can read it. Until then, dates it covers use other files or cannot be priced.';
    case 'error':
      return 'Breaking B tries again at every data check.';
    case 'approval':
      return 'It passed its checks and waits for your approval, as Settings asks for. Approve it to price with it.';
    case 'terms':
      return 'The publisher changed the terms this file comes under, or they were never checked. Read them on the publisher’s page. If they still let Breaking B use the file, an updated source definition records that; until then it is not used.';
    case 'link':
      return 'Breaking B does not know this kind of link, so it did not follow it. Download the file from the publisher yourself and supply it below, or wait for an update that knows the link.';
    case 'layout':
      return 'Medicare changed this file’s columns. Fix how it is read on the Sources page, or wait for an update; prices keep using the release before it.';
    default:
      return '';
  }
}

/**
 * The Releases screen (ADM-04, ADM-05): every release, a row each, with its state; a held one with why, its checks and its
 * layout change; one in use that changed more than usual with its biggest changes and the publisher's page (ING-13,
 * ADR 0072). Approve, reject, retry and roll back are queued for ingestion, which checks each again, and so is a CMS
 * file an Admin supplies for a held release that has none (ING-21); dismissing the note about large changes is at once.
 */
@Component({
  selector: 'app-releases-page',
  imports: [Fold, Late, NgTemplateOutlet, ReadFailed, RouterLink, Status],
  styleUrl: './admin.scss',
  template: `
    <h1 id="releases-title" tabindex="-1">Releases</h1>
    <p class="intro">
      A release is one file of rates or rules as Medicare published it, such as the hospital rates
      for October 2026. Most load automatically. Come here when one is held: each says why it is not
      used yet; open it for what to do about it.
    </p>
    <p class="hint">
      A decision takes effect at the next data check. If a release changes after you review it, your
      approval does not apply to the changed one.
    </p>
    <div class="field">
      <label for="release-status">Show</label>
      <select id="release-status" (change)="show($any($event.target).value)">
        <option value="held" [selected]="filter() === 'held'">Held</option>
        <option value="published" [selected]="filter() === 'published'">Published</option>
        <option value="findings" [selected]="filter() === 'findings'">
          In use, changed more than usual
        </option>
        <option value="" [selected]="filter() === ''">All</option>
      </select>
    </div>
    @if (retryable().length > 1) {
      <div class="actions">
        <button type="button" id="retry-all" [attr.aria-disabled]="retrying()" (click)="retryAll()">
          Retry all {{ retryable().length }} that could not be loaded
        </button>
      </div>
    }
    <p role="status" class="hint" id="releases-notice" tabindex="-1">{{ notice() }}</p>
    @if (releases(); as list) {
      <!-- Those Breaking B checks again by itself, such as after a license was accepted: one card, nothing to do. -->
      @if (queued().length > 0) {
        <app-fold
          name="queued"
          [heading]="
            queued().length === 1
              ? '1 file is waiting its turn'
              : queued().length + ' files are waiting their turn'
          "
        >
          <ng-container answer>
            <app-status kind="info">Nothing to do.</app-status>
            Breaking B is working through Medicare’s files and checks these again automatically,
            under the licenses you have accepted. This page updates as each is done.
          </ng-container>
          <ul>
            @for (r of queued(); track r.id) {
              <li>{{ r.datasetTitle }}: {{ r.name }}</li>
            }
          </ul>
        </app-fold>
      }
      @for (r of listed(); track r.id) {
        <section [attr.aria-labelledby]="'release-' + r.id">
          <app-fold
            [name]="'release-' + r.id"
            [heading]="r.datasetTitle + ': ' + r.name"
            [compact]="true"
            [open]="opened().has(r.id)"
            (openChange)="fold(r.id, $event)"
          >
            <ng-container answer>
              <app-status [kind]="r.replacedAt ? 'muted' : (statusKinds[r.status] ?? 'info')">{{
                r.replacedAt
                  ? 'Replaced'
                  : (statusNames[r.status] ?? r.status) + (r.heldReason ? ':' : '')
              }}</app-status>
              @if (r.replacedAt; as at) {
                by a newer copy on {{ at.slice(0, 10) }}
              }
              @if (r.heldReason) {
                {{ why(r) }}
              }
              @if (r.from) {
                · Dates of service {{ datesText(r.from, r.to) }}
              }
              @if (r.pending) {
                · {{ waitingText(r.pending) }}
              }
              @if (noted(r) && !r.pending) {
                <!-- A note dismissed here keeps its place, so nothing below moves from under the pointer. -->
                <span class="steady">
                  <app-status
                    kind="info"
                    [class.unshown]="!r.findingsOpen"
                    [attr.aria-hidden]="r.findingsOpen ? null : true"
                    >Changed far more than usual</app-status
                  >
                  @if (!r.findingsOpen) {
                    <app-status kind="neutral">Note dismissed</app-status>
                  }
                </span>
              }
            </ng-container>
            <!-- What went wrong, in its own words, and what happens next: never only the kind of problem (ING-14). -->
            @if (r.status === 'held' && r.heldDetail; as detail) {
              @let told = heldDetail(detail);
              <p>{{ told }}</p>
              @if (told !== detail) {
                <p class="hint">Technical detail: {{ detail }}</p>
              }
            }
            @if (r.replacedAt) {
              <p>
                @if (r.usedBefore) {
                  Estimates use the newer copy, which has a row of its own here. Only an estimate
                  priced as published before {{ r.usedBefore }} still uses this one. There is
                  nothing to do.
                } @else {
                  No estimate uses this copy any more: the newer one has a row of its own here.
                  There is nothing to do.
                }
              </p>
            }
            @if (nextFor(r); as next) {
              <p class="hint">
                {{ next }}
                @if (unlicensed(r)) {
                  <a routerLink="/admin/licenses">Open Licenses</a>
                }
              </p>
            }
            @if (warned(r)) {
              <h3>What changed</h3>
              <p>
                {{ noted(r) ? 'Far more' : 'More' }} of this file changed than usual. Breaking B
                prices with it, and it is not on hold. If a change below is not what Medicare
                published, roll it back.
              </p>
              @if (changes().get(r.id); as c) {
                @if (c === 'failed') {
                  <p class="error">
                    The biggest changes could not be read.
                    <button type="button" class="link" (click)="readChanges(r.id)">
                      Try again
                    </button>
                  </p>
                } @else {
                  @if (c.removed; as gone) {
                    <p>
                      {{ goneText(gone, c, r) }}
                    </p>
                  }
                  @if (c.largest.length > 0) {
                    <div
                      class="scroll changes"
                      tabindex="0"
                      role="region"
                      [attr.aria-label]="'Biggest changes in ' + r.name"
                    >
                      <table>
                        <caption>
                          @if (c.comparedWithLater) {
                            Biggest differences from {{ c.comparedWith }}, a later file: Breaking B
                            has no earlier one
                          } @else {
                            Biggest changes since
                            {{ before(c) }}
                          }
                        </caption>
                        <thead>
                          <tr>
                            <th scope="col">Item</th>
                            <!-- In the order of their dates, so a rate that rose reads as one that rose. -->
                            <th scope="col" class="amount">
                              {{ c.comparedWithLater ? 'This file' : 'Before' }}
                            </th>
                            <th scope="col" class="amount">
                              {{ c.comparedWithLater ? 'Later file' : 'Now' }}
                            </th>
                          </tr>
                        </thead>
                        <tbody>
                          @for (a of c.largest; track $index) {
                            <tr>
                              <th scope="row">
                                {{ a.item }}
                                <div class="hint">
                                  {{ a.amount }}{{ a.description ? ': ' + a.description : '' }}
                                </div>
                              </th>
                              <td class="amount">
                                {{ dollars(c.comparedWithLater ? a.now : a.before) }}
                              </td>
                              <td class="amount">
                                {{ dollars(c.comparedWithLater ? a.before : a.now) }}
                              </td>
                            </tr>
                          }
                        </tbody>
                      </table>
                    </div>
                  } @else if (c.comparedWith === null) {
                    <p>There is no earlier file to compare its amounts with.</p>
                  } @else if (!c.withoutCpt && hasAmounts(r)) {
                    <p>
                      No single amount
                      {{ c.comparedWithLater ? 'is far from the one in' : 'moved far since' }}
                      {{ before(c) }}.
                      @if (!c.removed) {
                        Technical details lists what else changed.
                      }
                    </p>
                  }
                  @if (c.withoutCpt) {
                    <p class="hint">
                      CPT codes changed as much too. They are listed once CPT content is on for the
                      web app, on the CPT content page.
                    </p>
                  }
                  @if (c.page) {
                    <p>
                      <a [href]="c.page" target="_blank" rel="noopener noreferrer"
                        >Medicare’s page for this file</a
                      >
                    </p>
                  }
                }
              } @else {
                <p class="hint" role="status">Reading the biggest changes…</p>
              }
            }
            @if (r.checks.length > 0 && r.status !== 'published') {
              <h3>Checks</h3>
              <ng-container
                [ngTemplateOutlet]="checks"
                [ngTemplateOutletContext]="{ $implicit: r }"
              />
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
            @if (r.sha256 || (r.status === 'published' && r.checks.length > 0)) {
              <details class="technical">
                <summary>Technical details</summary>
                @if (r.status === 'published' && r.checks.length > 0) {
                  <h3>Checks</h3>
                  <ng-container
                    [ngTemplateOutlet]="checks"
                    [ngTemplateOutletContext]="{ $implicit: r }"
                  />
                }
                @if (r.sha256) {
                  <p class="hint mono">File SHA-256 {{ r.sha256 }}</p>
                }
              </details>
            } @else if (r.status === 'held' && beforeFile.has(r.heldReason ?? '') && !r.pending) {
              <h3>Supply the file</h3>
              <p class="hint">
                If Breaking B cannot download it, download it from CMS yourself and supply it here.
                It gets the same checks as a download.
              </p>
              <div class="field">
                <label [for]="'import-' + r.id">CMS file (ZIP)</label>
                <input #file type="file" accept=".zip,application/zip" [id]="'import-' + r.id" />
              </div>
              <div class="actions">
                <button
                  type="button"
                  [attr.aria-disabled]="supplying() === r.id"
                  (click)="supply(r, file.files?.item(0) ?? null)"
                >
                  {{ supplying() === r.id ? 'Sending the file…' : 'Supply the file' }}
                </button>
              </div>
              <p
                role="status"
                [id]="'supplied-' + r.id"
                [class.error]="supplied().get(r.id)?.wrong"
              >
                {{ supplied().get(r.id)?.text }}
              </p>
            }
            @if (r.status === 'held' && r.heldReason === 'layout' && account.aiOn()) {
              <h3>Propose a mapping</h3>
              <p class="hint">
                Foundry reads the old and new layouts and proposes how to read the new one. The
                proposal only changes how files are read; it waits under Sources for you to approve
                or reject, after a trial on this release.
              </p>
              <div class="actions">
                <button type="button" [disabled]="proposing() === r.id" (click)="propose(r)">
                  {{
                    proposing() === r.id ? 'Asking Foundry…' : 'Ask Foundry to propose a mapping'
                  }}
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
            @if (r.status === 'held' && r.heldReason === 'license' && !r.pending) {
              <p class="hint">
                It loads once its license is accepted: accept it on the
                <a routerLink="/admin/licenses">Licenses page</a>. Breaking B then checks it again
                within about a minute, and this page shows when it is no longer held.
              </p>
            }
            <div class="actions">
              @if (r.status === 'held') {
                @if (approvable.has(r.heldReason ?? '')) {
                  <button
                    type="button"
                    class="primary"
                    [attr.aria-disabled]="busy(r)"
                    (click)="act(r, 'approve')"
                  >
                    Approve
                  </button>
                }
                <button type="button" [attr.aria-disabled]="busy(r)" (click)="ask(r, 'reject')">
                  Reject…
                </button>
                <button type="button" [attr.aria-disabled]="busy(r)" (click)="act(r, 'retry')">
                  Retry
                </button>
              }
              @if (r.status === 'published' && !r.replacedAt) {
                @if (noted(r)) {
                  <button
                    type="button"
                    class="steady"
                    [attr.aria-disabled]="busy(r) || !r.findingsOpen"
                    (click)="act(r, 'keep')"
                  >
                    <span
                      [class.unshown]="!r.findingsOpen"
                      [attr.aria-hidden]="r.findingsOpen ? null : true"
                      >Dismiss this note</span
                    >
                    @if (!r.findingsOpen) {
                      <span>Dismissed</span>
                    }
                  </button>
                }
                <button type="button" [attr.aria-disabled]="busy(r)" (click)="ask(r, 'roll_back')">
                  Roll back…
                </button>
              }
            </div>
            <!-- What happened to this release's last action, beside its buttons. -->
            <p role="status" class="hint" [class.said]="noted(r)" [id]="'sent-' + r.id">
              {{ sent().get(r.id) ?? '' }}
            </p>
          </app-fold>
        </section>
      } @empty {
        @if (queued().length === 0) {
          <p class="hint">
            {{ filter() === 'held' ? 'No file is held. Nothing to do.' : 'No releases to show.' }}
          </p>
        }
      }
      <!-- What was read stays, with its open rows: one failed reading says so and is tried again. -->
      <app-late [late]="failed()" />
    } @else if (failed()) {
      <app-read-failed
        text="The releases could not be read."
        heading="releases-title"
        (again)="read()"
      />
    } @else {
      <p class="hint">Reading releases…</p>
    }
    <ng-template #checks let-release>
      <ul>
        @for (c of $any(release).checks; track $index) {
          <li>
            <app-status [kind]="checkKind(c)">{{ checkLabel(c) }}:</app-status>
            {{ c.detail }}
          </li>
        }
      </ul>
    </ng-template>
    <!-- A decision that cannot be taken back says what it does first. Cancel has the focus. -->
    <dialog
      #confirm
      class="confirm"
      aria-labelledby="confirm-heading"
      aria-describedby="confirm-text"
      (close)="asked.set(null)"
    >
      @if (asked(); as a) {
        <h2 id="confirm-heading">
          {{ a.action === 'reject' ? 'Reject' : 'Roll back' }} {{ a.release.datasetTitle }}:
          {{ a.release.name }}?
        </h2>
        <div id="confirm-text">
          <p>{{ consequence(a.action, a.release) }}</p>
          <p>This cannot be undone. A corrected release published later is not affected.</p>
        </div>
      }
      <div class="actions">
        <button type="button" (click)="cancel()">Cancel</button>
        <button type="button" class="primary" (click)="decide()">
          {{ asked()?.action === 'roll_back' ? 'Roll back release' : 'Reject release' }}
        </button>
      </div>
    </dialog>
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
    const name = checkName(check.name);
    return check.severity === 'critical' || check.severity === 'warning'
      ? `${name} (${check.severity})`
      : name;
  }

  /** Releases whose note was dismissed on this page: the note's places stay, saying so, until the page is left. */
  private readonly dismissed = signal<ReadonlySet<string>>(new Set());

  /** Whether the note that far more changed than usual is open, or was until it was dismissed here. */
  protected noted(release: Release): boolean {
    return release.findingsOpen || this.dismissed().has(release.id);
  }

  /** What a release is compared with, in words. */
  protected before(changes: Schemas['ReleaseChangesResponse']): string {
    return changes.comparedWithEarlierCopy
      ? 'the earlier copy of this file'
      : (changes.comparedWith ?? '');
  }

  /** Whether the file has amounts to compare; one of code pairs has none. */
  protected hasAmounts(release: Release): boolean {
    return release.checks.some((c) => c.name.endsWith(': extreme amounts'));
  }

  /** What was no longer in the file when it was loaded, by its first ten (ADM-04): other files loaded since may have it. */
  protected goneText(
    gone: Schemas['RemovedBody'],
    changes: Schemas['ReleaseChangesResponse'],
    release: Release,
  ): string {
    const [count, all, altered] = [Number(gone.count), Number(gone.of), Number(gone.altered)];
    const more = count - gone.items.length;
    const where = gone.fromNoPart
      ? 'in no file of this version'
      : changes.comparedWithEarlierCopy
        ? 'not in the new one'
        : changes.comparedAsPart
          ? 'not in this version'
          : 'not in this file';
    // An item has commas of its own: "A0428, contractor 01112, locality 05".
    const names = gone.items.join('; ');
    const day = release.publishedAt?.slice(0, 10);
    const of = `of the ${whole.format(all)} ${gone.pairs ? 'code pairs' : 'items'} ${changes.comparedAsPart ? 'compared from' : 'in'} ${this.before(changes)}`;
    const parts = [
      count > 0 &&
        `${whole.format(count)} ${of} ${count === 1 ? 'was' : 'were'} ${where}` +
          (names === '' ? '.' : `: ${names}${more > 0 ? `; and ${whole.format(more)} more` : ''}.`),
      altered > 0 &&
        `${whole.format(altered)} ${count > 0 ? (altered === 1 ? 'other pair' : 'other pairs') : of} ${altered === 1 ? 'was' : 'were'} there but changed, such as with an end date.`,
      gone.withoutCpt &&
        'CPT codes among them are listed once CPT content is on for the web app, on the CPT content page.',
    ].filter((part) => part !== false);
    return `${day ? `When this file was loaded on ${day}, ` : ''}${parts.join(' ')}`;
  }

  /** Whether a file in use changed more than usual; one a newer copy replaced is no longer in use. */
  protected warned(release: Release): boolean {
    if (release.status !== 'published' || release.replacedAt) {
      return false;
    }
    return release.checks.some((c) => c.severity === 'warning' || c.severity === 'critical');
  }

  /** A failed check holds the release; a finding is critical, a warning, or for information only. */
  protected checkKind(check: Schemas['ReleaseCheck']): StatusKind {
    if (!check.passed || check.severity === 'critical') {
      return 'critical';
    }
    return check.severity === 'warning' ? 'caution' : 'neutral';
  }
  protected readonly account = inject(AccountService);
  protected readonly datesText = datesText;
  /** The release a mapping proposal is being asked for (AI-05). */
  protected readonly proposing = signal<string | null>(null);
  protected readonly proposals = signal<ReadonlyMap<string, Schemas['MappingProposalResponse']>>(
    new Map(),
  );
  protected readonly queued = computed(() => (this.releases() ?? []).filter((r) => r.queued));
  /** Releases acted on here that the filter no longer finds: shown with their new state until it is changed. */
  private readonly kept = signal<readonly Kept[]>([]);
  protected readonly listed = computed(() =>
    withKept(
      (this.releases() ?? []).filter((r) => !r.queued),
      this.kept(),
    ),
  );
  /** Held releases that trying again can help: their file could not be downloaded or read, or something else failed. */
  protected readonly retryable = computed(() =>
    this.listed().filter(
      (r) =>
        r.status === 'held' &&
        ['error', 'file', 'link'].includes(r.heldReason ?? '') &&
        !this.busy(r),
    ),
  );
  protected readonly retrying = signal(false);

  /** Asks for each to be tried again, as Retry in its row does; what each came to shows there after the next data check. */
  protected async retryAll(): Promise<void> {
    if (this.retrying()) {
      return;
    }
    const list = this.retryable();
    this.retrying.set(true);
    let asked = 0;
    let refused = '';
    for (const release of list) {
      this.notice.set(`Asking for another try: ${String(asked)} of ${String(list.length)}…`);
      if (this.busy(release)) {
        continue;
      }
      const sent = this.start(release, 'retry');
      try {
        const response = await firstValueFrom(
          this.api.command(release.id, { action: 'retry', sha256: null, reviewedEvent: null }),
        );
        sent(`${response.detail} ${updates}`);
        asked++;
      } catch (error) {
        refused = refusal(error);
        sent(refused);
      }
    }
    this.retrying.set(false);
    this.recheckUntil = Date.now() + recheckFor;
    this.notice.set(
      `${String(asked)} of ${String(list.length)} are tried again at the next data check. Each row says what came of it.${refused ? ` The rest were refused: ${refused}` : ''}`,
    );
    // The button goes away once the list is read again, so a keyboard goes to what it came to now.
    if (document.activeElement?.id === 'retry-all') {
      document.getElementById('releases-notice')?.focus({ preventScroll: true });
    }
    this.read();
  }

  /** What supplying a file came to, beside its button; and the release a file is on its way for. */
  protected readonly supplied = signal<ReadonlyMap<string, { text: string; wrong: boolean }>>(
    new Map(),
  );
  protected readonly supplying = signal<string | null>(null);
  protected readonly why = heldWhy;
  protected readonly nextFor = heldNext;
  protected readonly heldDetail = heldDetail;
  protected readonly unlicensed = unlicensed;
  protected readonly approvable = approvable;
  /** Per release, what its last action is doing, shown in its card. */
  protected readonly sent = signal<ReadonlyMap<string, string>>(new Map());
  /** The releases an action was just sent for, until the list shows it waiting. */
  private readonly sending = signal<ReadonlySet<string>>(new Set());
  /** What was last asked for each release, to say it once it is done. */
  private readonly actions = new Map<string, Action>();
  private timer: ReturnType<typeof setTimeout> | undefined;
  private recheckUntil = Date.now() + recheckFor;
  /** Holds that come before the file is retrieved: an Admin may supply it (ING-21). */
  protected readonly beforeFile: ReadonlySet<string> = new Set(['file', 'link']);

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      clearTimeout(this.timer);
    });
    this.read();
  }

  read(): void {
    if (this.releases() === null) {
      this.failed.set(false);
    }
    clearTimeout(this.timer);
    const filter = this.filter();
    // The rows stay as they are, the page says that it is late, and the next reading asks again, until one succeeds.
    const missed = (): void => {
      if (filter === this.filter()) {
        this.failed.set(true);
        if (this.releases() !== null) {
          this.readLater();
        }
      }
    };
    this.api
      .releases(filter === 'findings' ? undefined : filter || undefined, filter === 'findings')
      .subscribe({
        next: (response) => {
          if (filter !== this.filter()) {
            return;
          }
          const gone = this.leaving(response.releases);
          if (gone.length === 0) {
            this.kept.set([]);
            this.take(response.releases);
            return;
          }
          // What became of them is asked for before the list changes, so their rows never go.
          this.api.releases().subscribe({
            next: (all) => {
              if (filter === this.filter()) {
                this.keep(gone, all.releases);
                this.take(response.releases);
              }
            },
            error: missed,
          });
        },
        error: missed,
      });
  }

  private take(list: readonly Release[]): void {
    const rows = withKept(list, this.kept());
    this.update(rows);
    this.releases.set(list);
    if (!this.looked) {
      this.looked = true;
      this.openFirst(list);
    }
    this.failed.set(false);
    this.recheck(rows);
  }

  /** The rows shown here that an action was asked for, and that this list no longer holds. */
  private leaving(next: readonly Release[]): string[] {
    return this.listed()
      .map((r) => r.id)
      .filter((id) => this.sent().has(id) && !next.some((r) => r.id === id));
  }

  private keep(ids: readonly string[], all: readonly Release[]): void {
    const rows = this.listed();
    this.kept.set(
      rows.flatMap((row, i) => {
        const now = ids.includes(row.id) ? all.find((r) => r.id === row.id) : undefined;
        return now ? [{ release: now, after: rows[i - 1]?.id ?? null }] : [];
      }),
    );
  }

  /** Whether the page has shown a list: only its first opens a row, so none opens as the filter changes. */
  private looked = false;
  /** The rows that are open: as the page is first read, the first that needs an Admin; from then on, as the Admin leaves them. */
  protected readonly opened = signal<ReadonlySet<string>>(new Set());

  protected readonly dollars = dollars;
  /** The biggest changes of each row opened so far, read as it opens. */
  protected readonly changes = signal<
    ReadonlyMap<string, Schemas['ReleaseChangesResponse'] | 'failed'>
  >(new Map());

  protected readChanges(id: string): void {
    const say = (what: Schemas['ReleaseChangesResponse'] | 'failed'): void => {
      this.changes.update((all) => new Map(all).set(id, what));
    };
    this.api.changes(id).subscribe({
      next: say,
      error: () => {
        say('failed');
      },
    });
  }

  protected fold(id: string, open: boolean): void {
    const release = this.listed().find((r) => r.id === id);
    if (open && release && this.warned(release)) {
      const known = this.changes().get(id);
      if (known === undefined || known === 'failed') {
        this.readChanges(id);
      }
    }
    this.opened.update((o) => {
      const next = new Set(o);
      if (open) {
        next.add(id);
      } else {
        next.delete(id);
      }
      return next;
    });
  }

  private openFirst(list: readonly Release[]): void {
    const first = list.find(
      (r) => !r.queued && r.pending === null && (r.status === 'held' || r.findingsOpen),
    );
    if (first) {
      this.fold(first.id, true);
    }
  }

  /** Whether a release's buttons wait: an action of it is being sent, or waits for ingestion. */
  protected busy(release: Release): boolean {
    return release.pending !== null || this.sending().has(release.id);
  }

  /** Says, in each card, when ingestion has done what was asked. */
  private update(next: readonly Release[]): void {
    const previous = [...this.queued(), ...this.listed()];
    const messages = new Map(this.sent());
    // Its button goes when the action is done, and focus with it, if it was there.
    const focused = (id: string) =>
      document
        .getElementById(`release-${id}`)
        ?.closest('section')
        ?.contains(document.activeElement);
    for (const [id] of this.sent()) {
      const now = next.find((r) => r.id === id);
      const before = previous.find((r) => r.id === id);
      if (this.sending().has(id)) {
        continue;
      }
      if (now === undefined) {
        messages.delete(id);
        if (before && focused(id)) {
          focusLater('releases-notice');
        }
      } else if (
        now.pending === null &&
        // It may be done before the page ever saw it waiting.
        (before?.pending ||
          before?.status !== now.status ||
          before.findingsOpen !== now.findingsOpen)
      ) {
        messages.set(
          id,
          now.status === 'held'
            ? 'Done, but the release is still held for the reason above.'
            : (outcomes[this.actions.get(id) ?? ''] ??
                `Done: ${(statusNames[now.status] ?? now.status).toLowerCase()}.`),
        );
        // Dismissing leaves its button, and the focus on it.
        if (focused(id) && this.actions.get(id) !== 'keep') {
          focusLater(`release-${id}`);
        }
      }
    }
    this.sent.set(messages);
  }

  /**
   * Reads the releases again while ingestion has something to do: an action waits, or a release waits for its license,
   * which an acceptance has it check again. It stops a while after the last action.
   */
  private recheck(list: readonly Release[]): void {
    const waiting = list.some(
      (r) => r.pending !== null || r.queued || (r.status === 'held' && r.heldReason === 'license'),
    );
    if (waiting && Date.now() < this.recheckUntil) {
      this.readLater();
    }
  }

  private readLater(): void {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      this.read();
    }, recheckEvery);
  }

  protected show(status: string): void {
    this.filter.set(status);
    this.kept.set([]);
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
    const say = (text: string, wrong: boolean): void => {
      this.supplied.update((all) => new Map(all).set(release.id, { text, wrong }));
      this.showAnswer(`supplied-${release.id}`);
    };
    if (this.supplying() !== null) {
      return;
    }
    if (file === null) {
      say('Choose the file first, in the box above.', true);
      document.getElementById(`import-${release.id}`)?.focus();
      return;
    }
    this.supplying.set(release.id);
    this.api.supply(release.id, file).subscribe({
      next: (response) => {
        this.supplying.set(null);
        say(response.detail, false);
        this.read();
      },
      error: (error: unknown) => {
        this.supplying.set(null);
        say(refusal(error), true);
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

  protected readonly waitingText = waitingText;
  protected readonly consequence = consequence;
  /** The decision being confirmed. */
  protected readonly asked = signal<{ release: Release; action: Final } | null>(null);
  private readonly confirm = viewChild.required<ElementRef<HTMLDialogElement>>('confirm');
  private askedAt = 0;

  /** Asks before a decision that cannot be taken back. */
  protected ask(release: Release, action: Final): void {
    if (this.busy(release)) {
      return;
    }
    this.asked.set({ release, action });
    this.askedAt = Date.now();
    this.confirm().nativeElement.showModal();
  }

  /** The second press of a double click on Reject or Roll back answers nothing: it was made before the question showed. */
  private tooSoon(): boolean {
    return Date.now() - this.askedAt < 500;
  }

  protected cancel(): void {
    if (!this.tooSoon()) {
      this.confirm().nativeElement.close();
    }
  }

  protected decide(): void {
    const asked = this.asked();
    if (asked && !this.tooSoon()) {
      this.confirm().nativeElement.close();
      this.act(asked.release, asked.action);
    }
  }

  protected act(release: Release, action: Action): void {
    if (this.busy(release) || (action === 'keep' && !release.findingsOpen)) {
      return;
    }
    const body: Schemas['CommandBody'] =
      action === 'approve'
        ? { action, sha256: release.sha256, reviewedEvent: release.lastEvent }
        : { action, sha256: null, reviewedEvent: null };
    const sent = this.start(release, action);
    const answer = `sent-${release.id}`;
    this.api.command(release.id, body).subscribe({
      next: (response) => {
        // Dismissing is done at once; ingestion carries out the others.
        if (action === 'keep') {
          this.dismissed.update((d) => new Set(d).add(release.id));
        }
        sent(action === 'keep' ? (outcomes['keep'] ?? '') : `${response.detail} ${updates}`);
        this.showAnswer(answer);
        this.read();
        // The banner on the other pages counts it no more.
        this.account.refresh();
      },
      error: (error: unknown) => {
        sent(refusal(error));
        this.showAnswer(answer);
      },
    });
  }

  /** An answer stands under its button, which may be the last thing in the window: scrolls just enough to show it. */
  private showAnswer(id: string): void {
    afterLayout(() => {
      uncover(document.getElementById(id));
    });
  }

  /** Marks an action as on its way in the release's row; the function it gives says what came of sending it. */
  private start(release: Release, action: Action): (message: string) => void {
    this.recheckUntil = Date.now() + recheckFor;
    this.actions.set(release.id, action);
    this.sending.update((s) => new Set(s).add(release.id));
    this.sent.update((m) => new Map(m).set(release.id, 'Sending…'));
    return (message) => {
      this.sending.update((s) => {
        const next = new Set(s);
        next.delete(release.id);
        return next;
      });
      this.sent.update((m) => new Map(m).set(release.id, message));
    };
  }
}
