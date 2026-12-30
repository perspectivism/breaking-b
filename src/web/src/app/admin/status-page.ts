import { Component, DestroyRef, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { systemName } from '../results/view';
import { Fold } from '../shared/fold';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { StatusTools } from './status-tools';
import { AdminApi, refusal } from './admin-api';
import { Late } from './late';
import { MeaningStateLine } from './meaning-state';
import { when } from '../shared/when';
import { today } from '../worksheet/model';
import { gaps, spansText } from './spans';
import {
  aiAnswer,
  filesAnswer,
  heldText,
  pricingAnswer,
  problemsFirst,
  muchChanged,
} from './status-answers';

/** How often a check someone asked for is followed, in milliseconds. */
const followEvery = 5000;

/**
 * The Status page (ADM-06): what to act on and the check for new files, then one row each for the dates of service that can
 * be priced, the files in use with those on hold or much changed (ADR 0072), AI, what else works with this instance, and jobs.
 */
@Component({
  selector: 'app-status-page',
  imports: [Fold, Late, MeaningStateLine, ReadFailed, RouterLink, Status, StatusTools],
  styleUrl: './admin.scss',
  template: `
    <h1 id="status-title" tabindex="-1">Status</h1>
    <p class="intro">
      Is Breaking B ready to price claims? Anything that needs your attention is listed first.
      Select a section below to see its details.
    </p>
    @if (status(); as s) {
      <h2>Needs attention</h2>
      @if (s.warnings.length === 0) {
        <p><app-status kind="neutral">Nothing needs an Admin now.</app-status></p>
      } @else {
        <ul class="attention">
          @for (w of s.warnings; track $index) {
            <li>
              <app-status [kind]="w.screen === 'findings' ? 'info' : 'caution'">{{
                w.text
              }}</app-status>
              @if (w.screen && w.screen !== 'setup') {
                @if (w.screen === 'findings') {
                  <a
                    class="follow"
                    routerLink="/admin/releases"
                    [queryParams]="{ show: 'findings' }"
                    >See what changed</a
                  >
                } @else {
                  <a class="follow" [routerLink]="'/admin/' + w.screen"
                    >Open {{ screens[w.screen] ?? w.screen }}</a
                  >
                }
              }
            </li>
          }
        </ul>
      }

      <h2>New files from Medicare</h2>
      <div class="card check-now">
        <p class="hint">
          Breaking B checks Medicare’s website for new files automatically, so you don’t need to do
          anything here.
          <span class="screen-only"
            >To check right away instead of waiting, use the button. It takes several minutes, and
            you can leave this page while it runs.</span
          >
        </p>
        <button type="button" class="steady" [attr.aria-disabled]="checking(s)" (click)="check(s)">
          <span [class.unshown]="checking(s)" [attr.aria-hidden]="checking(s) ? true : null"
            >Check for new files now</span
          >
          @if (checking(s)) {
            <span>Checking…</span>
          }
        </button>
        <!-- Last, so the room it keeps for a longer answer is the card's own lower edge. -->
        <p class="check-text" [class.clamp]="checking(s)">{{ checkText(s) }}</p>
        @if (checking(s)) {
          <div class="check-bar">
            <progress
              aria-label="Sets of files checked"
              [value]="s.fileCheck?.progress?.done ?? 0"
              [max]="s.fileCheck?.progress?.total ?? 1"
            ></progress>
            <div [style.width.%]="checkPart(s)"></div>
          </div>
        }
      </div>
      <p role="alert" class="error">{{ checkFailed() }}</p>

      <app-fold name="status-pricing" heading="What you can price">
        <ng-container answer>
          {{ pricing(s).text }}
        </ng-container>
        @if (s.dataRead) {
          <p class="hint">
            The dates of service each payment system can price: every dataset it needs is loaded for
            them.
          </p>
          <div class="scroll" tabindex="0" role="region" aria-label="Available pricing dates">
            <table>
              <thead>
                <tr>
                  <th scope="col">Payment system</th>
                  <th scope="col">Dates of service</th>
                  <th scope="col">Needs</th>
                </tr>
              </thead>
              <tbody>
                @for (p of s.availablePricingDates; track p.system) {
                  <tr>
                    <th scope="row">{{ systemName(p.system) }}</th>
                    <td>
                      {{ spansText(p.spans) }}
                      @if (gaps(p.spans); as between) {
                        @if (between.length > 0) {
                          <div class="hint">
                            Not priceable between them: {{ spansText(between) }}
                          </div>
                        }
                      }
                    </td>
                    <td>{{ titles(s, p.datasets) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        } @else {
          <p class="hint">Its dates of service are listed here once they are read.</p>
        }
      </app-fold>

      <app-fold name="status-files" heading="Medicare files">
        <ng-container answer>
          @let filesRow = files(s);
          @if (filesRow.problem) {
            <app-status kind="caution">{{ filesRow.problem }}.</app-status>
          }
          {{ filesRow.text }}
        </ng-container>
        @if (s.datasets.items.length > 0) {
          <div class="scroll" tabindex="0" role="region" aria-label="Data in use">
            <table class="files">
              <thead>
                <tr>
                  <th scope="col">Dataset</th>
                  <th scope="col">In use</th>
                  <th scope="col">Last checked</th>
                  <th scope="col">Next check</th>
                </tr>
              </thead>
              <tbody>
                @for (d of problemsFirst(s); track d.dataset) {
                  <tr>
                    <th scope="row">
                      {{ d.title }}
                      @if (held(s, d.dataset); as text) {
                        <div>
                          <app-status kind="caution">{{ text }}</app-status>
                          <a class="follow" routerLink="/admin/releases">See why</a>
                        </div>
                      }
                      @for (f of findings(s, d.dataset); track f.release) {
                        <div>
                          <app-status kind="info"
                            >In use, and changed far more than usual: {{ f.release }}</app-status
                          >
                          <a
                            class="follow"
                            routerLink="/admin/releases"
                            [queryParams]="{ show: 'findings' }"
                            >See what changed</a
                          >
                        </div>
                      }
                    </th>
                    <td>
                      @for (r of d.releases; track r.releaseId) {
                        <div>{{ r.name }}: {{ spansText(r.pricingDates) }}</div>
                      } @empty {
                        <span class="narrow hint">In use </span><span class="hint">None</span>
                      }
                    </td>
                    <td>
                      <span class="narrow hint">Last checked </span
                      >{{ d.checkedAt ? when(d.checkedAt) : 'Never' }}
                    </td>
                    <td>
                      @if (nextCheck(s, d.dataset); as next) {
                        <span class="narrow hint">Next check </span>{{ next }}
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        } @else {
          <p class="hint">Each set of files is listed here once it is in use.</p>
        }
      </app-fold>

      <app-fold name="status-ai" heading="AI features">
        <ng-container answer>
          @let aiStateRow = aiState(s);
          @if (aiStateRow.problem) {
            <app-status kind="caution">{{ aiStateRow.problem }}.</app-status>
          }
          {{ aiStateRow.text }}
          @if (s.ai.enabled && s.ai.connected && !aiStateRow.problem) {
            <app-meaning-state [first]="s.ai.searchByMeaning" />
          }
        </ng-container>
        @let ai = s.ai;
        <p>
          AI features {{ ai.enabled ? 'on' : 'off' }}; web lookup {{ ai.webLookup ? 'on' : 'off' }};
          {{
            ai.connected ? 'a Foundry resource is connected' : 'no Foundry resource is connected'
          }}.
          <a routerLink="/admin/settings" [queryParams]="{ open: 'ai' }">{{
            !ai.connected
              ? 'See how to connect one in Settings'
              : ai.enabled
                ? 'Change this in Settings'
                : 'Turn on AI features in Settings'
          }}</a>
        </p>
        @if (ai.connected) {
          @switch (ai.signedIn.state) {
            @case ('signedOut') {
              <p>
                <app-status kind="caution">Sign in to Foundry again.</app-status>
              </p>
            }
            @case ('differs') {
              <p>
                <app-status kind="critical"
                  >Signed in as object ID {{ ai.signedIn.objectId }}, not the runtime identity
                  {{ ai.signedIn.runtimeObjectId }}. Sign in again as the runtime
                  identity.</app-status
                >
              </p>
            }
            @case ('matches') {
              <p>Signed in as the runtime identity, object ID {{ ai.signedIn.objectId }}.</p>
            }
            @case ('unknown') {
              <p class="hint">The signed-in account's object ID could not be read.</p>
            }
          }
          <div class="scroll">
            <table>
              <caption>
                Model roles
              </caption>
              <thead>
                <tr>
                  <th scope="col">Role</th>
                  <th scope="col">Deployment</th>
                  <th scope="col">Model</th>
                  <th scope="col">Status</th>
                  <th scope="col">Last evaluation here</th>
                </tr>
              </thead>
              <tbody>
                @for (m of ai.models; track m.role) {
                  <tr>
                    <th scope="row">{{ roleNames[m.role] ?? m.role }}</th>
                    <td>{{ m.deployment }}</td>
                    <td>{{ m.model }}{{ m.modelVersion ? ' (' + m.modelVersion + ')' : '' }}</td>
                    <td>{{ statusNames[m.status] ?? m.status }}</td>
                    <td>
                      @if (m.evaluatedAt) {
                        {{ when(m.evaluatedAt) }}:
                        {{ m.evaluationMet ? 'met every measure' : 'a measure was not met' }}
                      } @else {
                        <span class="hint">Never</span>
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </app-fold>

      <app-fold name="status-tools" heading="Tools and addresses">
        <ng-container answer>
          Connect your own program or an AI assistant, see how the system is running, or query the
          data.
        </ng-container>
        <app-status-tools [addresses]="s.addresses" />
      </app-fold>

      <app-fold name="status-jobs" heading="Bulk jobs and Admin role">
        <ng-container answer>
          @let running = jobs(s);
          {{ running }} {{ s.hasAdmin === null ? 'Who is an Admin cannot be read.' : '' }}
          @if (s.hasAdmin === false) {
            <app-status kind="caution">No one is an Admin.</app-status>
          }
        </ng-container>
        <p>
          {{ running }} Bulk jobs price whole claim files, in the order they come.
          <a routerLink="/jobs">Open Bulk jobs</a>
        </p>
        <p>
          {{
            s.hasAdmin === null
              ? 'Breaking B cannot read from Microsoft Entra who holds the Admin role.'
              : s.hasAdmin
                ? 'Someone holds the Admin role, which these pages need.'
                : 'No one holds the Admin role, which these pages need.'
          }}
          <a routerLink="/admin/roles">Open Roles</a>
        </p>
      </app-fold>
      <!-- What was read stays, with its open rows: one failed reading says so and is tried again. -->
      <app-late [late]="failed()" />
    } @else if (failed()) {
      <app-read-failed
        text="The status could not be read."
        heading="status-title"
        (again)="read()"
      />
    } @else {
      <p class="hint" role="status">Reading the status…</p>
    }
  `,
})
export class StatusPage {
  protected readonly when = when;
  private readonly api = inject(AdminApi);
  protected readonly checkFailed = signal('');
  private readonly sending = signal(false);
  private timer: ReturnType<typeof setTimeout> | undefined;
  protected readonly status = signal<Schemas['AdminStatus'] | null>(null);
  protected readonly failed = signal(false);
  protected readonly systemName = systemName;
  protected readonly spansText = spansText;
  protected readonly gaps = gaps;
  protected readonly roleNames: Readonly<Partial<Record<string, string>>> = {
    embeddings: 'Embeddings (search by meaning)',
    explanations: 'Explanations and answers',
    proposals: 'Data change proposals',
  };
  protected readonly statusNames: Readonly<Partial<Record<string, string>>> = {
    compatible: 'Compatible, not evaluated',
    evaluated: 'Evaluated',
    provisional: 'Provisional',
  };
  protected readonly screens: Readonly<Partial<Record<string, string>>> = {
    cpt: 'CPT content',
    licenses: 'Licenses',
    releases: 'Releases',
    roles: 'Roles',
    sources: 'Sources',
  };

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      clearTimeout(this.timer);
    });
    this.read();
  }

  /** Whether a check someone asked for has not finished. */
  protected checking(status: Schemas['AdminStatus']): boolean {
    return this.sending() || (status.fileCheck != null && status.fileCheck.finishedAt === null);
  }

  /** What the last check asked for came to, or when each set of files was last looked at. */
  protected checkText(status: Schemas['AdminStatus']): string {
    const last = status.fileCheck;
    if (this.checking(status)) {
      const progress = last?.finishedAt === null ? last.progress : null;
      const [done, total] = [Number(progress?.done ?? 0), Number(progress?.total ?? 0)];
      if (done === 0) {
        return total > 0
          ? `Starting: ${String(total)} ${total === 1 ? 'set' : 'sets'} of files to check.`
          : 'Starting…';
      }
      return progress?.current
        ? `Checking ${String(done + 1)} of ${String(total)}: ${progress.current}`
        : `Checked all ${String(total)}. Loading what is new.`;
    }
    const latest = status.lastCheckedAt;
    if (last?.finishedAt && (latest === null || last.finishedAt >= latest)) {
      return `Checked ${when(last.finishedAt)}. ${last.detail ?? ''}`;
    }
    return latest ? `Last checked ${when(latest)}.` : 'Not checked yet.';
  }

  protected checkPart(status: Schemas['AdminStatus']): number {
    const progress = status.fileCheck?.progress;
    return progress ? (100 * Number(progress.done)) / Math.max(1, Number(progress.total)) : 0;
  }

  /** Asks for every set of files to be checked now, then follows it here (ADM-06). */
  protected check(status: Schemas['AdminStatus']): void {
    if (this.checking(status)) {
      return;
    }
    this.checkFailed.set('');
    this.sending.set(true);
    this.api.checkFiles().subscribe({
      next: (fileCheck) => {
        this.sending.set(false);
        // The answer is the check itself, so the card says it runs even when the next reading fails.
        this.status.update((s) => (s === null ? s : { ...s, fileCheck }));
        this.read();
      },
      error: (error: unknown) => {
        this.sending.set(false);
        this.checkFailed.set(refusal(error));
      },
    });
  }

  read(): void {
    if (this.status() === null) {
      this.failed.set(false);
    }
    this.api.status().subscribe({
      next: (status) => {
        this.failed.set(false);
        this.status.set(status);
        // Until data is read and in use, the page would show none, so it reads again on its own.
        this.follow(
          this.checking(status) || !status.dataRead || status.datasets.items.length === 0,
        );
      },
      error: () => {
        this.failed.set(true);
        this.follow(this.status() !== null);
      },
    });
  }

  private follow(on: boolean): void {
    clearTimeout(this.timer);
    if (on) {
      this.timer = setTimeout(() => {
        this.read();
      }, followEvery);
    }
  }

  protected readonly problemsFirst = problemsFirst;
  protected readonly files = filesAnswer;
  protected readonly held = heldText;
  protected readonly pricing = (status: Schemas['AdminStatus']) =>
    pricingAnswer(status, today(), systemName);
  protected readonly aiState = (status: Schemas['AdminStatus']) => aiAnswer(status.ai);

  /** A dataset's releases in use that changed far more than usual, until an Admin dismisses the note; smaller changes are on the Releases page (ADR 0072). */
  protected findings(status: Schemas['AdminStatus'], dataset: string): Schemas['ReleaseFinding'][] {
    return muchChanged(status).filter((f) => f.dataset === dataset);
  }

  protected jobs(status: Schemas['AdminStatus']): string {
    const [queued, running] = [Number(status.jobs.queued), Number(status.jobs.running)];
    return queued + running === 0
      ? 'No bulk job is running.'
      : `Bulk jobs: ${String(running)} running, ${String(queued)} waiting.`;
  }

  /** Datasets by the titles the Data in use table shows. */
  protected titles(status: Schemas['AdminStatus'], datasets: readonly string[]): string {
    return datasets
      .map((id) => status.datasets.items.find((d) => d.dataset === id)?.title ?? id)
      .join(', ');
  }

  protected nextCheck(status: Schemas['AdminStatus'], dataset: string): string {
    const next = status.nextChecks.find((c) => c.dataset === dataset);
    return next === undefined ? '' : next.paused ? 'Paused' : when(next.at);
  }
}
