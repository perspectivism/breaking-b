import { Component, DestroyRef, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { systemName } from '../results/view';
import { Fold } from '../shared/fold';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import { Late } from './late';
import { when } from '../shared/when';
import { today } from '../worksheet/model';
import { gaps, spansText } from './spans';
import { aiAnswer, filesAnswer, pricingAnswer, problemsFirst } from './status-answers';

/** How often a check someone asked for is followed, in milliseconds. */
const followEvery = 5000;

/**
 * The Status page (ADM-06): what to act on and the check for new files, then one row each for the dates of service that can
 * be priced, the files in use with their findings (ADR 0060), AI, and where the instance's parts are.
 */
@Component({
  selector: 'app-status-page',
  imports: [Fold, Late, ReadFailed, RouterLink, Status],
  styleUrl: './admin.scss',
  template: `
    <h1 id="status-title" tabindex="-1">Status</h1>
    <p class="intro">
      Is Breaking B ready to price claims? Anything that needs you comes first. Below it, open a row
      for its details.
    </p>
    @if (status(); as s) {
      <h2>Needs attention</h2>
      @if (s.warnings.length === 0) {
        <p><app-status kind="neutral">Nothing needs an Admin now.</app-status></p>
      } @else {
        <ul class="attention">
          @for (w of s.warnings; track $index) {
            <li>
              <app-status kind="caution">{{ w.text }}</app-status>
              @if (w.screen && w.screen !== 'setup') {
                @if (w.screen === 'findings') {
                  <a
                    class="follow"
                    routerLink="/admin/releases"
                    [queryParams]="{ show: 'findings' }"
                    >Open Releases</a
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
        <div>
          <p class="check-text">{{ checkText(s) }}</p>
          <p class="hint">
            Breaking B checks for new files automatically. Check now when Medicare has just
            published one, or when its website was down.
          </p>
        </div>
        <button type="button" class="steady" [attr.aria-disabled]="checking(s)" (click)="check(s)">
          <span [class.away]="checking(s)" [attr.aria-hidden]="checking(s) ? true : null"
            >Check for new files now</span
          >
          @if (checking(s)) {
            <span>Checking…</span>
          }
        </button>
      </div>
      <p role="alert" class="error">{{ checkFailed() }}</p>

      <app-fold name="status-pricing" heading="What you can price">
        <ng-container answer>
          {{ pricing(s).text }}
        </ng-container>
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
                        <div class="hint">Not priceable between them: {{ spansText(between) }}</div>
                      }
                    }
                  </td>
                  <td>{{ titles(s, p.datasets) }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      </app-fold>

      <app-fold name="status-files" heading="Medicare files">
        <ng-container answer>
          @let filesRow = files(s);
          @if (filesRow.problem) {
            <app-status kind="caution">{{ filesRow.problem }}.</app-status>
          }
          {{ filesRow.text }}
        </ng-container>
        <div class="scroll" tabindex="0" role="region" aria-label="Data in use">
          <table>
            <thead>
              <tr>
                <th scope="col">Dataset</th>
                <th scope="col">Releases</th>
                <th scope="col">Last checked</th>
                <th scope="col">Next check</th>
              </tr>
            </thead>
            <tbody>
              @for (d of problemsFirst(s); track d.dataset) {
                <tr>
                  <th scope="row">
                    {{ d.title }}
                    @if (d.heldSince) {
                      <app-status kind="caution">Held since {{ d.heldSince }}</app-status>
                    }
                    @for (f of findings(s, d.dataset); track f.release) {
                      <div>
                        <app-status [kind]="f.severity === 'critical' ? 'critical' : 'caution'"
                          >{{ f.severity === 'critical' ? 'Critical' : 'Warning' }}: large changes
                          in {{ f.release }}</app-status
                        >
                        @if (f.waitsForDecision) {
                          <a
                            class="follow"
                            routerLink="/admin/releases"
                            [queryParams]="{ show: 'findings' }"
                            >Keep it or roll it back</a
                          >
                        }
                      </div>
                    }
                  </th>
                  <td>
                    @for (r of d.releases; track r.releaseId) {
                      <div>{{ r.name }}: {{ spansText(r.pricingDates) }}</div>
                    } @empty {
                      <span class="hint">None</span>
                    }
                  </td>
                  <td>{{ d.checkedAt ? when(d.checkedAt) : 'Never' }}</td>
                  <td>{{ nextCheck(s, d.dataset) }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      </app-fold>

      <app-fold name="status-ai" heading="AI">
        <ng-container answer>
          @let aiStateRow = aiState(s);
          @if (aiStateRow.problem) {
            <app-status kind="caution">{{ aiStateRow.problem }}.</app-status>
          }
          {{ aiStateRow.text }}
        </ng-container>
        @let ai = s.ai;
        <p>
          AI features {{ ai.enabled ? 'on' : 'off' }}; web lookup {{ ai.webLookup ? 'on' : 'off' }};
          {{
            ai.connected ? 'a Foundry resource is connected' : 'no Foundry resource is connected'
          }}.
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

      <app-fold name="status-addresses" heading="Addresses and jobs">
        <ng-container answer>
          Links to the API, MCP server and Grafana. Bulk jobs: {{ s.jobs.queued }} queued,
          {{ s.jobs.running }} running.
        </ng-container>
        <dl>
          <dt>Web app</dt>
          <dd class="mono">{{ s.addresses.app }}</dd>
          <dt>API description</dt>
          <dd class="mono">
            <a [href]="s.addresses.apiDocs">{{ s.addresses.apiDocs }}</a>
          </dd>
          <dt>Model Context Protocol (MCP) server</dt>
          <dd class="mono">{{ s.addresses.mcp }}</dd>
          <dt>Grafana</dt>
          <dd class="mono">
            @if (s.addresses.grafana) {
              <a [href]="s.addresses.grafana">{{ s.addresses.grafana }}</a>
            } @else {
              <span class="hint">Not set</span>
            }
          </dd>
        </dl>
        <ul>
          <li>
            Bulk jobs:
            {{ s.jobs.queued }} queued, {{ s.jobs.running }} running.
          </li>
          <li>
            Admin role:
            {{
              s.hasAdmin === null
                ? 'Entra cannot be read'
                : s.hasAdmin
                  ? 'assigned'
                  : 'no one holds it'
            }}.
          </li>
        </ul>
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
      return 'Checking now. This page says when it is done.';
    }
    const latest = status.datasets.items
      .map((d) => d.checkedAt)
      .filter((at): at is string => at !== null)
      .sort()
      .at(-1);
    if (last?.finishedAt && (latest === undefined || last.finishedAt >= latest)) {
      return `Checked ${when(last.finishedAt)}. ${last.detail ?? ''}`;
    }
    return latest ? `Last checked ${when(latest)}.` : 'Not checked yet.';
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
        this.follow(this.checking(status));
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
  protected readonly pricing = (status: Schemas['AdminStatus']) =>
    pricingAnswer(status, today(), systemName);
  protected readonly aiState = (status: Schemas['AdminStatus']) => aiAnswer(status.ai);

  /** What the checks of a dataset's releases in use found: each is published; critical ones wait for a decision. */
  protected findings(status: Schemas['AdminStatus'], dataset: string): Schemas['ReleaseFinding'][] {
    return status.findings.filter((f) => f.dataset === dataset);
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
