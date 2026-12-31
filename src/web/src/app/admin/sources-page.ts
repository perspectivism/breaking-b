import { Component, computed, inject, signal, viewChild } from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { afterLayout, uncover } from '../shared/bring-into-view';
import { focusLater } from '../shared/focus-later';
import { Said } from '../shared/said';
import { Fold } from '../shared/fold';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import { Leave } from './leave';
import { when } from '../shared/when';

type Source = Schemas['SourceItem'];

/** A change being typed: new landing pages, or a whole definition. */
interface Draft {
  readonly mode: 'move' | 'edit';
  readonly text: string;
  /** What the box held at first: until it differs, there is nothing to save. */
  readonly from: string;
}

const origins: Readonly<Partial<Record<string, string>>> = {
  built_in: 'Built in',
  foundry: 'Proposed by Foundry',
  manual: 'Edited by an Admin',
  mapping_pack: 'Mapping pack',
};

/**
 * The Sources screen (ING-17, ADM-05): where each dataset's releases are listed and the definition in use. An Admin
 * moves a landing page in one step; any other edit, and each mapping pack, waits here to be approved or rejected,
 * after trying it on a held release beside that release's layout change.
 */
@Component({
  selector: 'app-sources-page',
  imports: [Fold, Leave, ReadFailed, Status],
  styleUrl: './admin.scss',
  template: `
    <h1 id="sources-title" tabindex="-1">Sources</h1>
    <p class="intro">
      Where Breaking B looks for each Medicare file, and how it reads the file’s columns. You rarely
      need this page: come here when Medicare moves a page or changes a file’s layout, and a release
      is held because of it.
    </p>

    <h2 id="waiting-title" tabindex="-1">Waiting for a decision</h2>
    <p role="status" class="hint">{{ said.at('waiting') }}</p>
    @if (waiting(); as list) {
      @for (w of list; track w.id) {
        <section class="card" [attr.aria-labelledby]="'waiting-' + w.id">
          <h3 [id]="'waiting-' + w.id">{{ titleOf(w.dataset) }}, version {{ w.version }}</h3>
          <p>
            {{ origins[w.origin] ?? w.origin }}, by {{ who(w.createdBy) }}, {{ when(w.createdAt) }}
          </p>
          <details>
            <summary>Definition</summary>
            <pre>{{ w.yaml }}</pre>
          </details>
          @if (w.trialRelease) {
            <p>
              Tried on {{ w.trialRelease }}:
              @if (w.trialPassed === null || w.trialPassed === undefined) {
                <app-status kind="info">Waits for the next data check</app-status>
              } @else {
                <app-status [kind]="w.trialPassed ? 'neutral' : 'critical'">{{
                  w.trialPassed ? 'Passed' : 'Failed'
                }}</app-status>
                {{ w.trialDetail }}
              }
            </p>
          }
          @for (r of heldFor(w.dataset); track r.id) {
            <div class="trial">
              <p>
                <strong>{{ r.name }}</strong> is held.
                @if (changes(r); as c) {
                  Columns gone: {{ c.missing }}. New columns: {{ c.unexpected }}.
                }
              </p>
              <button type="button" (click)="tryOn(w.id, r)">Try on {{ r.name }}</button>
            </div>
          }
          <div class="actions">
            <button type="button" class="primary" (click)="decide(w.id, 'approve')">Approve</button>
            <button type="button" (click)="decide(w.id, 'reject')">Reject</button>
          </div>
          <p role="status" class="hint" [id]="'said-' + w.id">{{ said.at(w.id) }}</p>
        </section>
      } @empty {
        <p class="hint">Nothing waits.</p>
      }
    }

    <h2>Datasets</h2>
    <div class="field" [class.screen-only]="filter() === ''">
      <label for="source-filter">Find a dataset</label>
      <input
        id="source-filter"
        type="search"
        autocomplete="off"
        placeholder="Name or web address"
        [value]="filter()"
        (input)="filter.set($any($event.target).value)"
      />
    </div>
    <p role="status" class="hint">{{ count() }}</p>
    @if (failed()) {
      <app-read-failed
        text="The sources could not be read."
        heading="sources-title"
        (again)="read()"
      />
    }
    @for (s of shown(); track s.dataset) {
      <section [attr.aria-labelledby]="'source-' + s.dataset">
        <app-fold
          [name]="'source-' + s.dataset"
          [heading]="s.title"
          [level]="3"
          [compact]="true"
          [open]="opened().has(s.dataset)"
          (openChange)="fold(s.dataset, $event)"
        >
          <ng-container answer>
            @if (s.pageProblem) {
              <app-status kind="caution">Problem at the last check</app-status>
            } @else {
              {{ origins[s.origin] ?? s.origin }}, version {{ s.version }}
            }
            @if (typedIn(s.dataset) && !opened().has(s.dataset)) {
              <span class="line"><app-status kind="info">A change not saved yet</app-status></span>
            }
          </ng-container>
          @if (s.pageProblem; as problem) {
            <p>{{ problem }}</p>
            @if (s.mayHaveMoved && account.webLookupOn()) {
              @if (located().get(s.dataset); as found) {
                <div
                  class="locate"
                  role="region"
                  tabindex="-1"
                  [id]="'locate-' + s.dataset"
                  [attr.aria-label]="
                    (found.approved ? 'Pages checked for ' : 'Will be sent to Foundry for ') +
                    s.title
                  "
                >
                  @if (found.approved) {
                    <ul>
                      @for (c of found.candidates; track $index) {
                        <li>
                          <app-status [kind]="c.status === 'proposed' ? 'info' : 'muted'">{{
                            candidateNames[c.status] ?? c.status
                          }}</app-status>
                          @if (c.url) {
                            <span class="mono">{{ c.url }}</span>
                          }
                          {{ c.reason }}
                        </li>
                      } @empty {
                        <li>No page was found.</li>
                      }
                    </ul>
                    @if (found.candidates.some(proposed)) {
                      <p class="hint">The proposal waits above, under Waiting for a decision.</p>
                    }
                  } @else {
                    <p>Foundry may search the web using these details:</p>
                    <ul>
                      @for (item of sentItems(found); track item[0]) {
                        <li>{{ item[0] }}: “{{ item[1] }}”</li>
                      }
                    </ul>
                    <p class="hint">
                      {{ found.backend.note }}
                      <a [href]="found.backend.terms" target="_blank" rel="noopener noreferrer"
                        >{{ found.backend.name }} terms</a
                      >
                    </p>
                    <div class="actions">
                      <button type="button" (click)="forget(s)">Cancel</button>
                      <button type="button" class="primary" (click)="locate(s, true)">
                        Approve and search
                      </button>
                    </div>
                  }
                </div>
              } @else {
                <div class="actions">
                  <button type="button" [id]="'search-' + s.dataset" (click)="locate(s, false)">
                    Search the web for the new page · Paid lookup
                  </button>
                </div>
              }
            }
          }
          <p>
            ID <span class="mono">{{ s.dataset }}</span>. Version {{ s.version }},
            {{ origins[s.origin] ?? s.origin
            }}{{ s.approvedBy ? ', approved by ' + who(s.approvedBy) : '' }}
          </p>
          <p>Landing pages:</p>
          <ul>
            @for (page of s.landingPages; track page) {
              <li class="mono">{{ page }}</li>
            }
          </ul>
          <p class="hint">
            Terms checked at <span class="mono">{{ s.termsSource }}</span>
          </p>
          @if (drafts().get(s.dataset); as draft) {
            @if (draft.mode === 'move') {
              <div class="field">
                <label [for]="'pages-' + s.dataset">New landing pages, one per line</label>
                <textarea
                  [id]="'pages-' + s.dataset"
                  rows="3"
                  [value]="draft.text"
                  (input)="type(s, draft.mode, $any($event.target).value)"
                ></textarea>
              </div>
              <div class="actions">
                <button type="button" (click)="cancel(s, 'move')">Cancel</button>
                <button type="button" class="primary" (click)="move(s, draft.text)">Move</button>
              </div>
            } @else {
              <div class="field">
                <label [for]="'yaml-' + s.dataset">Definition, with a higher version</label>
                <textarea
                  [id]="'yaml-' + s.dataset"
                  rows="16"
                  [value]="draft.text"
                  (input)="type(s, draft.mode, $any($event.target).value)"
                ></textarea>
              </div>
              <div class="actions">
                <button type="button" (click)="cancel(s, 'edit')">Cancel</button>
                <button type="button" class="primary" (click)="save(s, draft.text)">
                  Save for approval
                </button>
              </div>
            }
          } @else {
            <div class="actions">
              <button type="button" [id]="'move-' + s.dataset" (click)="startMove(s)">
                Move landing pages
              </button>
              <button type="button" [id]="'edit-' + s.dataset" (click)="startEdit(s)">
                Edit definition
              </button>
            </div>
          }
          <p role="status" class="hint" [id]="'said-' + s.dataset">{{ said.at(s.dataset) }}</p>
        </app-fold>
      </section>
    }
    <app-leave [unsaved]="unsaved()" />
  `,
})
export class SourcesPage {
  protected readonly when = when;
  protected readonly account = inject(AccountService);
  /** Web searches for moved landing pages (AI-15): the preview, then what was checked. */
  protected readonly located = signal<ReadonlyMap<string, Schemas['LocateSourceResponse']>>(
    new Map(),
  );
  protected readonly candidateNames: Readonly<Record<string, string>> = {
    held: 'Not proposed',
    proposed: 'Proposed',
    rejected: 'Rejected',
  };
  private readonly api = inject(AdminApi);
  protected readonly sources = signal<readonly Source[]>([]);
  protected readonly waiting = signal<readonly Schemas['WaitingDefinition'][] | null>(null);
  /** Held releases that have their file, to try a waiting definition on (ING-17). */
  protected readonly held = signal<readonly Schemas['AdminRelease'][]>([]);
  protected readonly failed = signal(false);
  /** Each action's message, beside its button. */
  protected readonly said = new Said();
  protected readonly who = (id: string): string => this.account.who(id);
  /** What is being typed, by dataset, until it is saved or canceled: starting one change never drops another. */
  protected readonly drafts = signal<ReadonlyMap<string, Draft>>(new Map());
  protected readonly origins = origins;
  protected readonly filter = signal('');
  /** The rows that are open: as first read, those whose pages cannot be read; from then on, as the Admin leaves them. */
  protected readonly opened = signal<ReadonlySet<string>>(new Set());
  /** Those the search finds, by title, any whose pages cannot be read first. */
  protected readonly shown = computed(() => {
    const words = this.filter().trim().toLowerCase();
    return this.sources()
      .filter((s) =>
        [s.title, s.dataset, ...s.landingPages].some((t) => t.toLowerCase().includes(words)),
      )
      .sort(
        (a, b) =>
          Number(!!b.pageProblem) - Number(!!a.pageProblem) || a.title.localeCompare(b.title),
      );
  });
  protected readonly count = computed(() => {
    const [found, all] = [this.shown().length, this.sources().length];
    const wrong = this.shown().filter((s) => s.pageProblem).length;
    const said =
      found === all ? `${String(all)} datasets.` : `${String(found)} of ${String(all)} datasets.`;
    return wrong === 0
      ? said
      : `${said} ${String(wrong)} had a problem at the last check, listed first.`;
  });

  protected fold(dataset: string, open: boolean): void {
    this.opened.update((o) => {
      const next = new Set(o);
      if (open) {
        next.add(dataset);
      } else {
        next.delete(dataset);
      }
      return next;
    });
  }

  constructor() {
    this.read();
  }

  read(): void {
    this.failed.set(false);
    this.api.sources().subscribe({
      next: (response) => {
        if (this.sources().length === 0) {
          this.opened.set(
            new Set(response.sources.filter((s) => s.pageProblem).map((s) => s.dataset)),
          );
        }
        this.sources.set(response.sources);
      },
      error: () => {
        this.failed.set(true);
      },
    });
    this.api.mappings().subscribe({
      next: (response) => {
        this.waiting.set(response.waiting);
      },
      error: () => {
        this.failed.set(true);
      },
    });
    this.api.releases('held').subscribe({
      next: (response) => {
        this.held.set(response.releases.filter((r) => r.sha256 !== null));
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  /** A dataset by the name its row shows, or by its ID when no row does. */
  protected titleOf(dataset: string): string {
    return this.sources().find((s) => s.dataset === dataset)?.title ?? dataset;
  }

  protected heldFor(dataset: string): readonly Schemas['AdminRelease'][] {
    return this.held().filter((r) => r.dataset === dataset);
  }

  /** A held release's layout change in words, when it has one. */
  protected changes(
    release: Schemas['AdminRelease'],
  ): { missing: string; unexpected: string } | null {
    const diff = release.layoutDiff as
      { missing?: unknown; unexpected?: unknown } | null | undefined;
    if (typeof diff !== 'object' || diff === null) {
      return null;
    }
    const words = (value: unknown): string =>
      Array.isArray(value) && value.length > 0 ? value.map(String).join(', ') : 'none';
    return { missing: words(diff.missing), unexpected: words(diff.unexpected) };
  }

  protected tryOn(id: string, release: Schemas['AdminRelease']): void {
    this.api.tryMapping(id, release.id).subscribe({
      next: (response) => {
        this.waiting.set(response.waiting);
        this.said.set(
          id,
          `It is tried on ${release.name} at the next data check; nothing changes.`,
        );
      },
      error: (error: unknown) => {
        this.refuse(id, error);
      },
    });
  }

  protected type(source: Source, mode: Draft['mode'], text: string): void {
    this.drafts.update((d) =>
      new Map(d).set(source.dataset, { mode, text, from: d.get(source.dataset)?.from ?? text }),
    );
  }

  /** Whether a dataset's change was started and holds something else than what it started from. */
  protected typedIn(dataset: string): boolean {
    const draft = this.drafts().get(dataset);
    return draft !== undefined && draft.text !== draft.from;
  }

  /** What leaving the page would drop. */
  protected readonly unsaved = computed(() =>
    [...this.drafts().keys()].filter((d) => this.typedIn(d)).map((d) => this.titleOf(d)),
  );
  readonly leave = viewChild.required(Leave);

  /** Says why something was refused under its buttons, in view: on a phone that place is often below the window. */
  private refuse(place: string, error: unknown): void {
    this.said.set(place, refusal(error));
    afterLayout(() => {
      uncover(document.getElementById(`said-${place}`));
    });
  }

  private drop(source: Source): void {
    this.drafts.update((d) => new Map([...d].filter(([dataset]) => dataset !== source.dataset)));
  }

  protected cancel(source: Source, mode: Draft['mode']): void {
    this.drop(source);
    focusLater(`${mode}-${source.dataset}`);
  }

  protected startMove(source: Source): void {
    this.type(source, 'move', source.landingPages.join('\n'));
    focusLater(`pages-${source.dataset}`);
  }

  protected startEdit(source: Source): void {
    this.api.definition(source.dataset).subscribe({
      next: (yaml) => {
        this.type(source, 'edit', yaml);
        focusLater(`yaml-${source.dataset}`);
      },
      error: (error: unknown) => {
        this.refuse(source.dataset, error);
      },
    });
  }

  protected move(source: Source, text: string): void {
    const pages = text
      .split('\n')
      .map((p) => p.trim())
      .filter((p) => p.length > 0);
    this.api.moveLandingPages(source.dataset, pages).subscribe({
      next: (response) => {
        this.sources.set(response.sources);
        this.drop(source);
        this.said.set(source.dataset, `Moved. The next check reads the new pages.`);
        focusLater(`source-${source.dataset}`);
      },
      error: (error: unknown) => {
        this.refuse(source.dataset, error);
      },
    });
  }

  protected save(source: Source, yaml: string): void {
    this.api.editMapping(yaml).subscribe({
      next: (response) => {
        this.waiting.set(response.waiting);
        this.drop(source);
        this.said.set(
          source.dataset,
          'Saved. It waits above, under Waiting for a decision, for an Admin to approve it.',
        );
        focusLater(`source-${source.dataset}`);
      },
      error: (error: unknown) => {
        this.refuse(source.dataset, error);
      },
    });
  }

  protected decide(id: string, action: 'approve' | 'reject'): void {
    this.api.decideMapping(id, action).subscribe({
      next: (response) => {
        this.waiting.set(response.waiting);
        this.said.set(
          'waiting',
          action === 'approve'
            ? 'Approved. The next check uses it, and reads any held release with it.'
            : 'Rejected. It stays on record and is never used.',
        );
        focusLater('waiting-title');
        this.api.sources().subscribe((s) => {
          this.sources.set(s.sources);
        });
      },
      error: (error: unknown) => {
        this.refuse(id, error);
      },
    });
  }

  protected sentItems(found: Schemas['LocateSourceResponse']): [string, string][] {
    return Object.entries(found.sent);
  }

  protected proposed(candidate: Schemas['LocateCandidate']): boolean {
    return candidate.status === 'proposed';
  }

  /** Preview, then, once approved, the search; a proposal is listed with the waiting changes. */
  protected locate(source: Schemas['SourceItem'], approved: boolean): void {
    this.api.locateSource(source.dataset, approved).subscribe({
      next: (found) => {
        this.located.update((all) => new Map(all).set(source.dataset, found));
        focusLater(`locate-${source.dataset}`);
        if (approved) {
          this.read();
        }
      },
      error: (error: unknown) => {
        this.refuse(source.dataset, error);
      },
    });
  }

  protected forget(source: Schemas['SourceItem']): void {
    this.located.update((all) => {
      const next = new Map(all);
      next.delete(source.dataset);
      return next;
    });
    focusLater(`search-${source.dataset}`);
  }
}
