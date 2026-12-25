import { Component, DestroyRef, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { Said } from '../shared/said';
import { ReadFailed } from '../shared/read-failed';
import { Status, type StatusKind } from '../shared/status';
import { when } from '../shared/when';
import { AdminApi, refusal } from './admin-api';

const effects: Readonly<Record<string, { readonly text: string; readonly kind: StatusKind }>> = {
  mayAffect: { text: 'May affect', kind: 'caution' },
  noEffect: { text: 'No effect', kind: 'neutral' },
  unclear: { text: 'Unclear', kind: 'muted' },
};

/** How often the list is read again while documents are still to come, in milliseconds. */
const followEvery = 15_000;

/**
 * The Documents screen (AI-06): the CMS documents Breaking B keeps, with how many passages changed in each newest
 * version, and Foundry's analyses of those changes for review. An analysis proposes; it never changes a rule, a
 * test or a price, and its suggested tests take expected values from CMS sources only.
 */
@Component({
  selector: 'app-documents-page',
  imports: [ReadFailed, RouterLink, Status],
  styleUrl: './admin.scss',
  template: `
    <h1 id="documents-title" tabindex="-1">Documents</h1>
    <p class="intro">
      Medicare’s manuals and notices, which Breaking B reads for payment rules and quotes when it
      explains a price. Come here to see which ones it has, and what a changed one may affect.
    </p>

    @if (account.aiOn() || open().length > 0) {
      <h2>Analyses</h2>
      <p class="hint">
        When a CMS document changes, Foundry can say which rules the changed passages may affect.
        Its analysis is for review: nothing changes until a rule and its tests are changed by hand.
      </p>
      <p role="status" class="hint">{{ said.at('analyses') }}</p>
      @for (a of open(); track a.id) {
        <section class="card" [attr.aria-labelledby]="'analysis-' + a.id">
          <h3 [id]="'analysis-' + a.id">{{ a.title }}</h3>
          <p><app-status kind="info">AI analysis</app-status> {{ a.summary }}</p>
          <p class="hint">
            {{ a.passages }} changed passages sent{{
              asNumber(a.passagesLeftOut) > 0 ? ', ' + a.passagesLeftOut + ' left out' : ''
            }}. Asked by {{ account.who(a.createdBy) }}, {{ when(a.createdAt) }}.
          </p>
          <ul>
            @for (f of a.findings; track $index) {
              <li>
                <app-status [kind]="effect(f.effect).kind">{{ effect(f.effect).text }}</app-status>
                {{ f.change }}
                @if (f.rule) {
                  <span class="hint"
                    >Rule: <span class="mono">{{ f.rule }}</span></span
                  >
                }
                @if (f.test) {
                  <span class="hint">Test to write: {{ f.test }}</span>
                }
                <a [href]="f.passage.url" target="_blank" rel="noopener noreferrer">{{
                  passageName(f.passage)
                }}</a>
              </li>
            }
          </ul>
          <div class="actions">
            <button type="button" (click)="dismiss(a)">Set aside</button>
          </div>
          <p role="status" class="hint">{{ said.at(a.id) }}</p>
        </section>
      } @empty {
        <p class="hint">No analyses wait for review.</p>
      }
    }

    <h2>Kept documents</h2>
    @if (documents()?.length === 0) {
      <p role="status">
        @if (downloads()) {
          None yet. They download last, after all of Medicare’s price files, and show here as they
          come in. Prices do not wait for them.
        } @else {
          None yet: automatic downloads are off.
          <a routerLink="/admin/settings">Turn them on in Settings, under Data updates</a>
        }
      </p>
    } @else if (documents(); as docs) {
      <div class="scroll" tabindex="0" role="region" aria-label="Kept documents">
        <table>
          <caption class="visually-hidden">
            Kept documents
          </caption>
          <thead>
            <tr>
              <th scope="col">Document</th>
              <th scope="col">Retrieved</th>
              <th scope="col">Changed passages</th>
              <th scope="col"><span class="visually-hidden">Actions</span></th>
            </tr>
          </thead>
          <tbody>
            @for (d of docs; track d.id) {
              <tr>
                <td>{{ d.title }}</td>
                <td>{{ d.retrievedAt ? when(d.retrievedAt) : 'Not yet' }}</td>
                <td>
                  {{ d.hasPrevious ? d.changedPassages : d.retrievedAt ? 'First version' : '' }}
                </td>
                <td>
                  @if (account.aiOn() && asNumber(d.changedPassages) > 0) {
                    <button
                      type="button"
                      [disabled]="analyzing() === d.id"
                      [attr.aria-label]="
                        (analyzing() === d.id ? 'Analyzing changes to ' : 'Analyze changes to ') +
                        d.title
                      "
                      (click)="analyze(d)"
                    >
                      {{ analyzing() === d.id ? 'Analyzing changes…' : 'Analyze changes' }}
                    </button>
                  }
                  <p role="status" class="hint">{{ said.at(d.id) }}</p>
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    } @else if (failed()) {
      <app-read-failed
        text="The documents could not be read."
        heading="documents-title"
        (again)="read()"
      />
    } @else {
      <p class="hint">Reading documents…</p>
    }
  `,
})
export class DocumentsPage {
  private readonly api = inject(AdminApi);
  protected readonly account = inject(AccountService);
  protected readonly when = when;
  protected readonly documents = signal<readonly Schemas['DocumentBody'][] | null>(null);
  protected readonly open = signal<readonly Schemas['PolicyAnalysisBody'][]>([]);
  protected readonly failed = signal(false);
  protected readonly analyzing = signal<string | null>(null);
  /** Each action's message, beside its button. */
  protected readonly said = new Said();

  /** Whether Breaking B downloads them, or an Admin turned that off. */
  protected readonly downloads = signal(true);
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      clearTimeout(this.timer);
    });
    this.read();
  }

  /** Reads the list again while some are still to come, so nobody has to reload the page. */
  private follow(r: Schemas['DocumentsResponse']): void {
    clearTimeout(this.timer);
    if (r.autoDownload && (r.documents.length === 0 || r.documents.some((d) => !d.retrievedAt))) {
      this.timer = setTimeout(() => {
        this.api.documents().subscribe({
          next: (next) => {
            this.take(next);
          },
          error: () => {
            this.follow(r);
          },
        });
      }, followEvery);
    }
  }

  private take(r: Schemas['DocumentsResponse']): void {
    this.documents.set(r.documents);
    this.downloads.set(r.autoDownload);
    this.follow(r);
  }

  read(): void {
    this.failed.set(false);
    this.api.documents().subscribe({
      next: (r) => {
        this.take(r);
      },
      error: () => {
        this.failed.set(true);
      },
    });
    this.api.policyAnalyses().subscribe({
      next: (r) => {
        this.show(r.analyses);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  protected asNumber(value: number | string): number {
    return Number(value);
  }

  protected effect(name: string): { readonly text: string; readonly kind: StatusKind } {
    return effects[name] ?? { text: name, kind: 'muted' };
  }

  protected passageName(p: Schemas['PolicyPassage']): string {
    const pages =
      String(p.firstPage) === String(p.lastPage)
        ? `page ${String(p.firstPage)}`
        : `pages ${String(p.firstPage)}–${String(p.lastPage)}`;
    return [p.section ?? p.heading, pages].filter(Boolean).join(', ');
  }

  protected analyze(document: Schemas['DocumentBody']): void {
    this.analyzing.set(document.id);
    this.api.analyze(document.id).subscribe({
      next: (analysis) => {
        this.analyzing.set(null);
        this.open.update((all) => [analysis, ...all.filter((a) => a.id !== analysis.id)]);
        this.said.set(document.id, 'Analyzed: its analysis is first under Analyses.');
      },
      error: (error: unknown) => {
        this.analyzing.set(null);
        this.said.set(document.id, refusal(error));
      },
    });
  }

  protected dismiss(analysis: Schemas['PolicyAnalysisBody']): void {
    this.api.dismissAnalysis(analysis.id).subscribe({
      next: (r) => {
        this.show(r.analyses);
        this.said.set('analyses', `${analysis.title}: set aside.`);
      },
      error: (error: unknown) => {
        this.said.set(analysis.id, refusal(error));
      },
    });
  }

  private show(analyses: readonly Schemas['PolicyAnalysisBody'][]): void {
    this.open.set(analyses.filter((a) => a.dismissedAt === null));
  }
}
