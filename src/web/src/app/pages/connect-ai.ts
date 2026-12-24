import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '../api/api';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { CopyText } from '../shared/copy-text';
import { docsLink } from '../shared/docs';
import { ReadFailed } from '../shared/read-failed';

/** The question to try first: HCPCS Level II codes from a file every instance loads. */
const question =
  'Using Breaking B, what does Medicare allow for a basic ambulance ride (A0428) with 10 miles (A0425), picked up in ZIP code 10001 today?';

/**
 * How to use Breaking B from an AI assistant (MCP-06): the command for this instance, ready to copy, how to sign in, a
 * question to try, and whether CPT codes are included. For everyone who can price, not only an Admin.
 */
@Component({
  selector: 'app-connect-ai',
  imports: [CopyText, ReadFailed, RouterLink],
  styles: `
    :host {
      display: block;
      max-width: var(--width-text);
    }

    h2 {
      margin: var(--space-5) 0 var(--space-2);
      font-size: var(--font-size-large);
    }

    h3 {
      margin: var(--space-4) 0 var(--space-1);
      font-size: var(--font-size-body);
    }
  `,
  template: `
    <h1 id="connect-title" tabindex="-1">Connect an AI assistant</h1>
    <p>
      An AI assistant such as Claude Code or Codex can look up codes and price claims here, with the
      same amounts and sources as the worksheet. It cannot see your bulk jobs or change settings.
    </p>
    @if (connection(); as c) {
      @if (blocked()) {
        <p>
          People cannot connect an assistant to this instance yet, because Microsoft sign-in for
          assistants is not set up. Ask the person who runs Breaking B to
          <a [href]="signInDocs" rel="noopener noreferrer" target="_blank">set it up</a>.
        </p>
      } @else {
        <section aria-labelledby="add-heading">
          <h2 id="add-heading">1. Add Breaking B to your assistant</h2>
          <p>
            Run the command for the one you use in a terminal{{
              thisComputer() ? ' on this computer' : ''
            }}.
          </p>
          @if (c.signIn) {
            <p>
              The second line opens Microsoft’s sign-in page in your browser. Use the same account
              as here.
            </p>
          }
          <h3>Claude Code</h3>
          <app-copy-text name="the Claude Code command" [text]="claude()" />
          <p class="hint">Already open? Close Claude Code and open it again.</p>
          <h3>Codex</h3>
          <app-copy-text name="the Codex command" [text]="codex()" />
          <h3>Another assistant</h3>
          <p>
            Add a remote MCP server of the type Streamable HTTP, with this address{{
              c.clientId ? ' and client ID' : ''
            }}.
            @if (thisComputer()) {
              The assistant has to run on this computer: one that runs on a website cannot reach it.
            }
          </p>
          <app-copy-text name="the address" [text]="c.address" />
          @if (c.clientId; as id) {
            <app-copy-text name="the client ID" [text]="id" />
          }
        </section>

        <section aria-labelledby="try-heading">
          <h2 id="try-heading">2. Try a question</h2>
          <app-copy-text name="the question" [text]="question" [words]="true" />
          <p>
            The answer should name the Medicare price list it used, such as the ambulance fee
            schedule.
          </p>
        </section>

        <section aria-labelledby="know-heading">
          <h2 id="know-heading">Good to know</h2>
          <ul>
            <li>
              <strong>Patient privacy:</strong> your assistant sends what you type to the company
              that runs its AI. Leave out names and anything else that identifies a patient.
            </li>
            <li>
              <strong>CPT codes:</strong>
              @if (c.cptCodes) {
                included, under the license an Admin accepted.
              } @else {
                not included, so claims with CPT codes are refused; other HCPCS codes work.
                @if (admin()) {
                  <a routerLink="/admin/cpt">Turn them on under CPT content</a>, for the MCP server
                  and for MCP’s AI use.
                } @else {
                  An Admin can turn them on.
                }
              }
            </li>
          </ul>
        </section>
      }
    } @else if (failed()) {
      <app-read-failed
        text="The address could not be read."
        heading="connect-title"
        (again)="read()"
      />
    } @else {
      <p class="hint">Reading the address…</p>
    }
  `,
})
export class ConnectAi {
  protected readonly question = question;
  protected readonly signInDocs = docsLink('mcp.md#sign-in');
  protected readonly admin = inject(AccountService).isAdmin;
  private readonly api = inject(Api);
  protected readonly connection = signal<Schemas['McpConnectionResponse'] | null>(null);
  protected readonly failed = signal(false);
  /** Sign-in is needed, and there is no client ID for people to sign in with (ADR 0011). */
  protected readonly blocked = computed(
    () => this.connection()?.signIn === true && !this.connection()?.clientId,
  );
  /** Breaking B answers only on the computer it runs on, which is then this one. */
  protected readonly thisComputer = computed(() =>
    /^https?:\/\/(localhost|127\.0\.0\.1|\[::1\])[:/]/.test(this.connection()?.address ?? ''),
  );
  protected readonly claude = computed(() => {
    const id = this.connection()?.clientId;
    const address = this.connection()?.address ?? '';
    const add = 'claude mcp add --scope user --transport http';
    return id
      ? `${add} --client-id ${id} breaking-b ${address}\nclaude mcp login breaking-b`
      : `${add} breaking-b ${address}`;
  });
  protected readonly codex = computed(() => {
    const id = this.connection()?.clientId;
    const add = `codex mcp add breaking-b --url ${this.connection()?.address ?? ''}`;
    return id ? `${add} --oauth-client-id ${id}\ncodex mcp login breaking-b` : add;
  });

  constructor() {
    this.read();
  }

  protected read(): void {
    this.failed.set(false);
    this.api.mcpConnection().subscribe({
      next: (connection) => {
        this.connection.set(connection);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }
}
