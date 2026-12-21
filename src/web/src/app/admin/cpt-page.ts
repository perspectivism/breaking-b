import { Component, computed, inject, signal, viewChild } from '@angular/core';
import type { Schemas } from '../api/api';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import {
  ChannelsForm,
  LicenseForm,
  channelNames,
  destinationNames,
  modeHints,
  modeNames,
} from './cpt-parts';
import { PaymentModifiers } from './payment-modifiers';
import { when } from '../shared/when';

const removalWords = 'remove all CPT content';

/**
 * The CPT content page (ADM-02): the mode in force and why, CMS's license text with its statements, the channels
 * that serve Level I content, its AI uses, uploaded descriptions, and removal of all of it. Every change applies at
 * once on this server and within seconds on the others (ADR 0026).
 */
@Component({
  selector: 'app-cpt-page',
  imports: [ChannelsForm, LicenseForm, PaymentModifiers, Status],
  styleUrl: './admin.scss',
  template: `
    <h1>CPT content</h1>
    <p>
      Current Procedural Terminology (CPT) codes and descriptions belong to the American Medical
      Association. Breaking B uses them only under a license you accept here, and only where you
      allow.
    </p>
    <p role="status" class="hint">{{ notice() }}</p>
    @if (cpt(); as c) {
      <h2>In force</h2>
      <p>
        <app-status [kind]="c.mode === 'none' ? 'muted' : 'neutral'">{{
          modeNames[c.mode]
        }}</app-status>
        @if (c.chosen !== c.mode) {
          (chosen: {{ modeNames[c.chosen] }})
        }
      </p>
      @if (c.withdrawn) {
        <p>
          <app-status kind="caution">{{ c.withdrawn }}</app-status>
        </p>
      }
      @if (c.accepted; as a) {
        <p>
          Accepted by {{ a.acceptedBy }} on {{ when(a.acceptedAt) }} for
          {{ modeNames[a.purpose] ?? a.purpose }} {{ a.endsOn ? '; ends ' + a.endsOn : '' }}.
        </p>
        <button type="button" (click)="withdraw()">Withdraw the license</button>
      }

      <h2>Accept the license</h2>
      <div class="field">
        <label for="cpt-mode">Mode</label>
        <select id="cpt-mode" (change)="mode.set($any($event.target).value)">
          <option value="download" [selected]="mode() === 'download'">
            {{ modeNames['download'] }}
          </option>
          <option value="upload" [selected]="mode() === 'upload'">{{ modeNames['upload'] }}</option>
        </select>
      </div>
      <p class="hint">{{ modeHints[mode()] }}</p>
      <app-license-form [cpt]="c" [mode]="mode()" (accepted)="accept($event)" />

      <h2>Where CPT content is served</h2>
      <p class="hint">
        Serving now: {{ serving() || 'nowhere' }}. A channel serves only while the license holds.
      </p>
      <app-channels-form [channels]="c.channels" (changed)="channels.set($event)" />
      <button type="button" (click)="saveChannels()">Save channels</button>

      <h2>AI use of CPT content</h2>
      <p class="hint">Off for each destination until you confirm its statement.</p>
      @for (d of destinationsFor(c); track d) {
        <section class="card" [attr.aria-labelledby]="'ai-' + d">
          <h3 [id]="'ai-' + d">{{ destinationNames[d] }}</h3>
          @if (attested(c, d); as line) {
            <p>Allowed by {{ line.acceptedBy }} on {{ when(line.acceptedAt) }}.</p>
            <button type="button" (click)="withdrawAi(d)">Withdraw</button>
          } @else {
            <div class="check">
              <input type="checkbox" [id]="'ai-check-' + d" #check />
              <label [for]="'ai-check-' + d">{{ c.aiStatements[d] }}</label>
            </div>
            <button type="button" (click)="check.checked && attest(c, d)">Allow</button>
          }
        </section>
      } @empty {
        <p class="hint">
          Nothing here uses AI yet: no Foundry resource is connected and the MCP channel is off.
        </p>
      }

      <app-payment-modifiers />

      @if (c.mode === 'upload' || c.chosen === 'upload') {
        <h2>Uploaded descriptions</h2>
        <p class="hint">
          A comma-separated file with the columns code, type and description, up to 50 MB. Nothing
          from it is logged or sent anywhere. Search shows uploaded descriptions once Level I codes
          are priced, in a later version.
        </p>
        <div class="field">
          <label for="cpt-file">File</label>
          <input
            id="cpt-file"
            type="file"
            accept=".csv,text/csv"
            (change)="file.set($any($event.target).files?.[0] ?? null)"
          />
        </div>
        <div class="field">
          <label for="cpt-year">Edition year</label>
          <input
            id="cpt-year"
            type="number"
            inputmode="numeric"
            [value]="year()"
            (input)="year.set(+$any($event.target).value)"
          />
        </div>
        <button type="button" [disabled]="file() === null" (click)="upload()">Upload</button>
        @if (c.uploads.length > 0) {
          <ul>
            @for (u of c.uploads; track u.id) {
              <li>
                {{ u.fileName }}, edition {{ u.editionYear }}: {{ u.descriptions }} descriptions, by
                {{ u.uploadedBy }} on {{ when(u.uploadedAt) }}
              </li>
            }
          </ul>
        }
      }

      <h2>Remove all CPT content</h2>
      @if (c.removalPending) {
        <p>
          <app-status kind="info"
            >Removal asked for on {{ when(c.removalPending) }}; ingestion carries it out when it
            next runs.</app-status
          >
        </p>
      } @else {
        <p>
          Deletes CPT codes, descriptions and modifiers loaded from CMS files, the payment modifiers
          read from CMS’s manuals, uploaded descriptions, and archived original files, and withdraws
          the license.
        </p>
        <div class="field">
          <label for="cpt-remove">Type “{{ removalWords }}” to confirm</label>
          <input
            id="cpt-remove"
            type="text"
            autocomplete="off"
            (input)="removal.set($any($event.target).value)"
          />
        </div>
        <button type="button" [disabled]="removal() !== removalWords" (click)="remove()">
          Remove
        </button>
      }
    } @else if (failed()) {
      <p role="alert">
        <app-status kind="critical">The CPT content page could not be read.</app-status>
        <button type="button" (click)="read()">Try again</button>
      </p>
    } @else {
      <p class="hint">Reading…</p>
    }
  `,
})
export class CptPage {
  protected readonly when = when;
  private readonly api = inject(AdminApi);
  protected readonly cpt = signal<Schemas['CptBody'] | null>(null);
  protected readonly failed = signal(false);
  protected readonly notice = signal('');
  protected readonly mode = signal<'download' | 'upload'>('download');
  protected readonly channels = signal<Schemas['CptChannels'] | null>(null);
  protected readonly file = signal<File | null>(null);
  protected readonly year = signal(new Date().getFullYear());
  protected readonly removal = signal('');
  private readonly modifiers = viewChild(PaymentModifiers);
  protected readonly modeNames = modeNames;
  protected readonly modeHints = modeHints;
  protected readonly destinationNames = destinationNames;
  protected readonly removalWords = removalWords;
  protected readonly serving = computed(() => {
    const serving = this.cpt()?.serving ?? {};
    return channelNames
      .filter((c) => serving[c.key] === true)
      .map((c) => c.text)
      .join(', ');
  });

  constructor() {
    this.read();
  }

  read(): void {
    this.failed.set(false);
    this.api.cpt().subscribe({
      next: (cpt) => {
        this.show(cpt);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  /**
   * The AI destinations whose line applies (CPT-05): Foundry when connected, MCP while its channel is on. Web lookup
   * is not available in this version. A line already allowed stays listed, so it can be withdrawn.
   */
  protected destinationsFor(cpt: Schemas['CptBody']): string[] {
    return ['foundry', 'mcp', 'web_search'].filter(
      (d) =>
        this.attested(cpt, d) !== undefined ||
        (d === 'foundry' && cpt.foundryConnected) ||
        (d === 'mcp' && cpt.channels.mcp === true),
    );
  }

  protected attested(cpt: Schemas['CptBody'], destination: string): Schemas['AiLine'] | undefined {
    return cpt.ai.find((a) => a.destination === destination);
  }

  protected accept(body: Schemas['AcceptanceBody']): void {
    this.change(this.api.accept(body), 'License accepted.');
  }

  protected withdraw(): void {
    this.change(this.api.withdraw(), 'License withdrawn. CPT content stops being used now.');
  }

  protected saveChannels(): void {
    const channels = this.channels() ?? this.cpt()?.channels ?? {};
    this.change(this.api.channels(channels), 'Channels saved.');
  }

  protected attest(cpt: Schemas['CptBody'], destination: string): void {
    this.change(
      this.api.attestAi(destination, cpt.aiStatements[destination] ?? ''),
      'AI use allowed.',
    );
  }

  protected withdrawAi(destination: string): void {
    this.change(this.api.withdrawAi(destination), 'AI use withdrawn.');
  }

  protected upload(): void {
    const file = this.file();
    if (file) {
      this.change(this.api.upload(file, this.year()), `${file.name} uploaded.`);
    }
  }

  protected remove(): void {
    this.change(this.api.remove(this.removal()), 'Removal asked for.');
  }

  private change(call: ReturnType<AdminApi['cpt']>, done: string): void {
    this.notice.set('');
    call.subscribe({
      next: (cpt) => {
        this.show(cpt);
        this.modifiers()?.read();
        this.notice.set(done);
      },
      error: (error: unknown) => {
        this.notice.set(refusal(error));
      },
    });
  }

  private show(cpt: Schemas['CptBody']): void {
    this.cpt.set(cpt);
    this.channels.set(null);
    if (cpt.chosen === 'download' || cpt.chosen === 'upload') {
      this.mode.set(cpt.chosen);
    }
  }
}
