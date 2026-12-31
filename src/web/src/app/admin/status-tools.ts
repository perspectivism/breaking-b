import { Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { CopyText } from '../shared/copy-text';
import { docsLink } from '../shared/docs';
import { today } from '../worksheet/model';
import { AdminApi } from './admin-api';

/**
 * What else works with this instance, and how to start with each (ADM-06): the REST API, an AI assistant, Grafana and the database. An
 * address alone says none of that, so each says what it is for first, and the API comes with a command that prices a line.
 */
@Component({
  selector: 'app-status-tools',
  imports: [CopyText, RouterLink],
  styleUrl: './admin.scss',
  styles: `
    // How to reach the database: each name beside its value, on a phone too.
    dl.database {
      display: grid;
      grid-template-columns: max-content 1fr;
      gap: var(--space-1) var(--space-4);
      margin: 0;

      dt {
        color: var(--color-text-secondary);
      }

      dd {
        margin: 0;
        overflow-wrap: anywhere;
      }
    }
  `,
  template: `
    @let a = addresses();
    <h3>Connect your own program (REST API)</h3>
    <p>Price claims from your billing system or a script, with the same amounts as here.</p>
    <p>Address, which every request starts with:</p>
    <app-copy-text name="the REST API address" [text]="a.api" />
    <p>
      @if (a.signIn) {
        Sign-in: each request needs a Microsoft Entra access token.
        <a [href]="signInDocs" target="_blank" rel="noopener noreferrer">How to get one</a>
      } @else {
        Sign-in: none needed on this local instance.
      }
    </p>
    <p>
      Try it: this prices a cane (E0100) for today. Run it in a terminal on macOS, Linux or Windows
      Subsystem for Linux (WSL).
      @if (a.signIn) {
        Put your token in place of YOUR_TOKEN.
      }
    </p>
    <app-copy-text name="the example command" [text]="example()" />
    <ul>
      <li>
        <a [href]="guideDocs" target="_blank" rel="noopener noreferrer">How to use the API</a>
      </li>
      <li>
        <a [href]="referenceDocs" target="_blank" rel="noopener noreferrer"
          >Every request and field</a
        >
      </li>
      <li>
        @if (a.signIn) {
          <!-- A link would arrive without the sign-in the file needs. -->
          <button type="button" class="link" (click)="download()">OpenAPI file</button>,
        } @else {
          <a [href]="a.apiDocs">OpenAPI file</a>,
        }
        which developer tools read
      </li>
    </ul>
    <p role="status" class="hint">{{ said() }}</p>

    <h3>Connect an AI assistant (MCP server)</h3>
    <p>
      Ask an assistant such as Claude Code or Codex to look up codes and price claims here.
      <a routerLink="/connect-ai">How to connect one</a>
    </p>

    <h3>See how the system is running (Grafana)</h3>
    @if (a.grafana) {
      <p>
        Charts of speed, errors and storage.
        <a [href]="a.grafana" target="_blank" rel="noopener noreferrer">Open Grafana</a>
      </p>
    } @else {
      <p>
        Charts of speed, errors and storage. This instance has no Grafana address set.
        <a [href]="settingDocs" target="_blank" rel="noopener noreferrer">How to set it</a>
      </p>
    }

    <h3>Look at the data with SQL (PostgreSQL)</h3>
    <p>
      For reports Breaking B does not have. This sign-in can only read, so nothing can be changed by
      mistake.
    </p>
    @if (database(); as d) {
      <p>The quickest way: run this in the folder you start Breaking B from. No password needed.</p>
      <app-copy-text name="the database command" [text]="queryCommand" />
      <p>For a SQL tool such as pgAdmin or DBeaver, on the computer that runs Breaking B:</p>
      <dl class="database">
        <dt>Server</dt>
        <dd>{{ d.server }}</dd>
        <dt>Port</dt>
        <dd>{{ d.port }}</dd>
        <dt>Database</dt>
        <dd>breakingb</dd>
        <dt>User</dt>
        <dd>breakingb_reader</dd>
        <dt>Password</dt>
        <dd>
          <a [href]="databaseDocs + '#local'" target="_blank" rel="noopener noreferrer"
            >How to get it</a
          >
        </dd>
      </dl>
    } @else {
      <p>
        <a [href]="databaseDocs" target="_blank" rel="noopener noreferrer">How to connect</a>
      </p>
    }
  `,
})
export class StatusTools {
  private readonly api = inject(AdminApi);
  readonly addresses = input.required<Schemas['Addresses']>();
  protected readonly signInDocs = docsLink('api.md#get-a-token');
  protected readonly guideDocs = docsLink('api.md');
  protected readonly referenceDocs = docsLink('reference/api.md');
  protected readonly settingDocs = docsLink('development.md#development-sign-in');
  protected readonly databaseDocs = docsLink('deployment/database-access.md');
  protected readonly queryCommand =
    'docker compose exec postgres psql -U breakingb_reader -d breakingb';
  protected readonly database = computed(() => {
    const at = this.addresses().database;
    const colon = at?.lastIndexOf(':') ?? -1;
    return at && colon > 0 ? { server: at.slice(0, colon), port: at.slice(colon + 1) } : null;
  });
  /** Why the OpenAPI file did not download, until the next try. */
  protected readonly said = signal('');

  protected download(): void {
    this.said.set('');
    this.api.apiDescription().subscribe({
      next: (blob) => {
        const link = document.createElement('a');
        link.href = URL.createObjectURL(blob);
        link.download = 'breaking-b-openapi.json';
        link.click();
        URL.revokeObjectURL(link.href);
      },
      error: () => {
        this.said.set('The OpenAPI file could not be downloaded. Try again.');
      },
    });
  }

  /** One line, ready to run: New York, since a ZIP code is needed for a local rate. */
  protected readonly example = computed(() => {
    const { api, signIn } = this.addresses();
    const line = {
      id: '1',
      code: 'E0100',
      modifiers: ['NU'],
      dateOfService: today(),
      location: { zip: '10001' },
    };
    return [
      `curl -s ${api}/price`,
      ...(signIn ? ["-H 'Authorization: Bearer YOUR_TOKEN'"] : []),
      "-H 'Content-Type: application/json'",
      `-d '${JSON.stringify({ lines: [line] })}'`,
    ].join(' \\\n  ');
  });
}
