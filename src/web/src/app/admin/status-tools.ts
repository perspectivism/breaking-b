import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { CopyText } from '../shared/copy-text';
import { docsLink } from '../shared/docs';
import { today } from '../worksheet/model';

/**
 * What else works with this instance, and how to start with each (ADM-06): the REST API, an AI assistant and Grafana. An
 * address alone says none of that, so each says what it is for first, and the API comes with a command that prices a line.
 */
@Component({
  selector: 'app-status-tools',
  imports: [CopyText, RouterLink],
  styleUrl: './admin.scss',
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
      <li><a [href]="a.apiDocs">OpenAPI file</a>, which developer tools read</li>
    </ul>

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
  `,
})
export class StatusTools {
  readonly addresses = input.required<Schemas['Addresses']>();
  protected readonly signInDocs = docsLink('api.md#get-a-token');
  protected readonly guideDocs = docsLink('api.md');
  protected readonly referenceDocs = docsLink('reference/api.md');
  protected readonly settingDocs = docsLink('development.md#development-sign-in');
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
