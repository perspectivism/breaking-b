import { Component, DestroyRef, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { systemName } from '../results/view';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import { when } from '../shared/when';
import { gaps, spansText } from './spans';

/** How often a check someone asked for is followed, in milliseconds. */
const followEvery = 5000;

/**
 * The Status page (ADM-06): where the instance's parts are, what to act on, the releases in use with findings
 * (ADR 0060), the data in use, the dates of service each payment system can price, and when each dataset is checked next.
 */
@Component({
  selector: 'app-status-page',
  imports: [ReadFailed, RouterLink, Status],
  styleUrl: './admin.scss',
  template: `
    <h1 id="status-title" tabindex="-1">Status</h1>
    <p class="intro">
      Is Breaking B ready to price claims? First comes anything that needs you, then the dates of
      service it can price and when it last checked Medicare for new files.
    </p>
    @if (failed()) {
      <app-read-failed
        text="The status could not be read."
        heading="status-title"
        (again)="read()"
      />
    } @else if (status(); as s) {
      <h2>Needs attention</h2>
      @if (s.warnings.length === 0) {
        <p><app-status kind="neutral">Nothing needs an Admin now.</app-status></p>
      } @else {
        <ul>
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

      <h2>Release findings</h2>
      <p class="hint">
        Releases in use whose checks found large changes. Each is published; critical ones wait for
        you to keep them or roll them back.
      </p>
      @if (s.findings.length === 0) {
        <p>
          <app-status kind="neutral"
            >No release in use has critical or warning findings.</app-status
          >
        </p>
      } @else {
        <ul>
          @for (f of s.findings; track f.dataset + f.release) {
            <li>
              <app-status [kind]="f.severity === 'critical' ? 'critical' : 'caution'">{{
                f.severity === 'critical' ? 'Critical' : 'Warning'
              }}</app-status>
              {{ f.datasetTitle }}: {{ f.release }}
              @if (f.waitsForDecision) {
                · waits for your decision
              }
            </li>
          }
        </ul>
        <a class="follow" routerLink="/admin/releases" [queryParams]="{ show: 'findings' }"
          >Open Releases</a
        >
      }

      <h2>Addresses</h2>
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

      <h2>Available pricing dates</h2>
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

      <h2>Data in use</h2>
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
            @for (d of byTitle(s.datasets.items); track d.dataset) {
              <tr>
                <th scope="row">
                  {{ d.title }}
                  @if (d.heldSince) {
                    <app-status kind="caution">Held since {{ d.heldSince }}</app-status>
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

      <h2>AI</h2>
      @let ai = s.ai;
      <p>
        AI features {{ ai.enabled ? 'on' : 'off' }}; web lookup {{ ai.webLookup ? 'on' : 'off' }};
        {{ ai.connected ? 'a Foundry resource is connected' : 'no Foundry resource is connected' }}.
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

      <h2>Features</h2>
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
      next: () => {
        this.sending.set(false);
        this.read();
      },
      error: (error: unknown) => {
        this.sending.set(false);
        this.checkFailed.set(refusal(error));
      },
    });
  }

  read(): void {
    this.failed.set(false);
    this.api.status().subscribe({
      next: (status) => {
        this.status.set(status);
        clearTimeout(this.timer);
        if (this.checking(status)) {
          this.timer = setTimeout(() => {
            this.read();
          }, followEvery);
        }
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  /** The Data in use table's rows, in the order of their titles. */
  protected byTitle(items: readonly Schemas['DatasetItem'][]): readonly Schemas['DatasetItem'][] {
    return [...items].sort((a, b) => a.title.localeCompare(b.title, 'en'));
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
