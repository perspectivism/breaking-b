import { Component, computed, inject, signal, viewChild } from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { Said } from '../shared/said';
import { Fold } from '../shared/fold';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import {
  ChannelsForm,
  LicenseForm,
  channelNames,
  headerProblem,
  destinationNames,
  everyChannel,
  modeHints,
  modeNames,
  uploadGuide,
  uploadHeader,
} from './cpt-parts';
import { Confirm } from './confirm';
import { withdrawWords } from './license-checklist';
import { PaymentModifiers } from './payment-modifiers';
import { when } from '../shared/when';
import {
  FieldChecks,
  descriptionsMostBytes,
  editionYearProblem,
  firstEditionYear,
  lastEditionYear,
  sizeProblem,
  typed,
} from '../shared/field-checks';
import { focusLater } from '../shared/focus-later';
import { Leave } from './leave';

const removalWords = 'remove all CPT content';

/** Says that MCP is a saved place that shows nothing yet, for want of its AI line (CPT-10); otherwise nothing. */
function mcpWaits(cpt: Schemas['CptBody']): string {
  return cpt.channels.mcp === true && cpt.serving.mcp !== true
    ? ' The MCP server shows CPT codes once you allow it under AI use of CPT content, below.'
    : '';
}

/**
 * The CPT content page (ADM-02): the mode in force and why, CMS's license text with its statements, the channels
 * that serve Level I content, its AI uses, uploaded descriptions, and removal of all of it, a row each: what waits for the
 * Admin starts open, the rest closed with its answer. Every change applies at
 * once on this server and within seconds on the others (ADR 0026).
 */
@Component({
  selector: 'app-cpt-page',
  imports: [ChannelsForm, Confirm, Fold, Leave, LicenseForm, PaymentModifiers, ReadFailed, Status],
  styleUrl: './admin.scss',
  template: `
    <h1 id="cpt-title" tabindex="-1">CPT content</h1>
    <p class="intro">
      Whether Breaking B uses CPT codes, where it may show them, and the lists of codes and
      modifiers that change what Medicare pays. Come here when Medicare changes one of those lists,
      or to change where CPT codes appear.
    </p>
    <p class="hint">
      Current Procedural Terminology (CPT) codes and descriptions belong to the American Medical
      Association. Breaking B uses them only under a license you accept here, and only where you
      allow.
    </p>
    @if (cpt(); as c) {
      <app-fold name="cpt-license" heading="License" [(open)]="open.license">
        <ng-container answer>
          <app-status [kind]="c.mode === 'none' ? 'muted' : 'neutral'">{{
            modeNames[c.mode]
          }}</app-status>
          @if (c.withdrawn; as why) {
            <span class="line">
              <app-status kind="caution">{{ notInForce(why) }}</app-status>
            </span>
          } @else if (c.chosen !== c.mode) {
            (chosen: {{ modeNames[c.chosen] }})
          }
          @if (acceptedText(c); as text) {
            <span class="line">{{ text }}</span>
          }
        </ng-container>
        @if (c.accepted) {
          <button type="button" (click)="withdraw()">Withdraw the license</button>
        }
        <p role="status" class="hint">{{ said.at('force') }}</p>

        <h3 id="cpt-accept" tabindex="-1">Accept the license</h3>
        <div class="field">
          <label for="cpt-mode">Mode</label>
          <select id="cpt-mode" (change)="mode.set($any($event.target).value)">
            <option value="download" [selected]="mode() === 'download'">
              {{ modeNames['download'] }}
            </option>
            <option value="upload" [selected]="mode() === 'upload'">
              {{ modeNames['upload'] }}
            </option>
          </select>
        </div>
        <p class="hint">
          {{ modeHints[mode()] }}
          @if (mode() === 'upload') {
            {{
              c.mode === 'upload' || c.chosen === 'upload'
                ? 'Upload it under Uploaded descriptions below.'
                : 'Once you accept the license, upload it under Uploaded descriptions on this page.'
            }}
            <a [href]="uploadGuide" target="_blank" rel="noopener noreferrer"
              >How to convert your AMA file</a
            >
          }
        </p>
        <app-license-form [cpt]="c" [mode]="mode()" (accepted)="accept($event)" />
        <p role="status" class="hint">{{ said.at('accept') }}</p>
      </app-fold>

      <app-fold name="cpt-places" heading="Where CPT codes show" [(open)]="open.places">
        <ng-container answer>Showing now: {{ serving() || 'nowhere' }}.</ng-container>
        <p class="hint">CPT codes show only while the license holds.</p>
        <app-channels-form [channels]="channels() ?? c.channels" (changed)="channels.set($event)" />
        <button type="button" (click)="saveChannels()">Save places</button>
        <p role="status" class="hint">{{ said.at('channels') }}</p>
      </app-fold>

      <app-fold name="cpt-ai" heading="AI use of CPT content" [(open)]="open.ai">
        <ng-container answer>
          <!-- A count, not names: it keeps its length as a use is allowed, so the buttons below stay put. -->
          @if (destinationsFor(c).length > 0) {
            Allowed for {{ allowed(c) }} of {{ destinationsFor(c).length }} AI uses.
          } @else {
            Nothing here uses AI yet.
          }
        </ng-container>
        <p class="hint">Off for each destination until you confirm its statement.</p>
        <p role="status" class="hint">{{ said.at('ai') }}</p>
        @for (d of destinationsFor(c); track d) {
          <section class="card" [attr.aria-labelledby]="'ai-' + d">
            <h3 [id]="'ai-' + d">{{ destinationNames[d] }}</h3>
            @if (attested(c, d); as line) {
              <!-- The statement stays, ticked, so Allow and Withdraw are in the same place. -->
              <div class="check">
                <input type="checkbox" [id]="'ai-check-' + d" checked disabled />
                <label [for]="'ai-check-' + d">{{ c.aiStatements[d] }}</label>
              </div>
              <button type="button" [id]="'ai-withdraw-' + d" (click)="withdrawAi(d, $event)">
                Withdraw
              </button>
              <p>Allowed by {{ account.who(line.acceptedBy) }} on {{ when(line.acceptedAt) }}.</p>
            } @else {
              <div class="check">
                <input type="checkbox" [id]="'ai-check-' + d" #check />
                <label [for]="'ai-check-' + d">{{ c.aiStatements[d] }}</label>
              </div>
              <button type="button" (click)="attest(c, d, check.checked)">Allow</button>
            }
            <p role="status" class="hint">{{ said.at('ai-' + d) }}</p>
          </section>
        } @empty {
          <p class="hint">
            Nothing here uses AI yet: Microsoft Foundry is not connected, and CPT codes do not show
            in the MCP server.
          </p>
        }
      </app-fold>

      <app-payment-modifiers (turnedDown)="reread()" />

      @if (c.mode === 'upload' || c.chosen === 'upload') {
        <app-fold name="cpt-uploads" heading="Uploaded descriptions" [(open)]="open.uploads">
          <ng-container answer>{{ editions(c) }}</ng-container>
          <p class="hint">
            Breaking B does not read the AMA's own file layouts: convert your AMA data file to a
            comma-separated file whose first line is <code>{{ uploadHeader }}</code>, one
            description a row, the type long, medium or short. Up to 50 MB and 200,000 descriptions.
            Nothing from it is logged, and AI gets it only as you allow under AI use of CPT content.
            For each code in your file, Breaking B shows your descriptions in place of the ones in
            CMS's files. Add a file for each year you have: the date of service chooses the edition.
          </p>
          <p class="actions">
            <button type="button" (click)="downloadTemplate()">Download a template</button>
            <a [href]="uploadGuide" target="_blank" rel="noopener noreferrer"
              >How to convert your AMA file</a
            >
          </p>
          <div class="field">
            <label for="cpt-file">File, up to 50 MB</label>
            <input
              id="cpt-file"
              type="file"
              accept=".csv,text/csv"
              [attr.aria-invalid]="checks.error('cpt-file') ? true : null"
              [attr.aria-describedby]="checks.describedBy('cpt-file')"
              (change)="pick($any($event.target).files?.[0] ?? null)"
            />
            @if (checks.error('cpt-file'); as message) {
              <p class="error" id="cpt-file-error">{{ message }}</p>
            }
          </div>
          <div class="field">
            <label for="cpt-year"
              >Edition year, from {{ firstEditionYear }} to {{ lastEditionYear }}</label
            >
            <input
              id="cpt-year"
              type="number"
              inputmode="numeric"
              [value]="year()"
              [attr.aria-invalid]="checks.error('cpt-year') ? true : null"
              [attr.aria-describedby]="checks.describedBy('cpt-year')"
              (input)="year.set(+$any($event.target).value); checks.typed('cpt-year')"
              (blur)="checks.leave('cpt-year')"
            />
            @if (checks.error('cpt-year'); as message) {
              <p class="error" id="cpt-year-error">{{ message }}</p>
            }
          </div>
          <button type="button" (click)="upload()">Upload</button>
          <p role="status" class="hint">{{ said.at('upload') }}</p>
          @if (c.uploads.length > 0) {
            <ul>
              @for (u of c.uploads; track u.id) {
                <li>
                  {{ u.fileName }}, edition {{ u.editionYear }}: {{ u.descriptions }} descriptions,
                  by {{ account.who(u.uploadedBy) }} on {{ when(u.uploadedAt) }}
                </li>
              }
            </ul>
          }
        </app-fold>
      }

      <app-fold name="cpt-remove-title" heading="Remove all CPT content">
        <ng-container answer>
          @if (c.removalPending) {
            <app-status kind="info"
              >Removal asked for on {{ when(c.removalPending) }}; ingestion carries it out when it
              next runs.</app-status
            >
          } @else {
            Deletes everything from CPT here and withdraws the license.
          }
        </ng-container>
        @if (!c.removalPending) {
          <p>
            Deletes CPT codes, descriptions and modifiers loaded from CMS files, the payment
            modifiers read from CMS’s manuals, uploaded descriptions, and archived original files,
            and withdraws the license.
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
        <p role="status" class="hint">{{ said.at('remove') }}</p>
      </app-fold>
    } @else if (failed()) {
      <app-read-failed
        text="The CPT content page could not be read."
        heading="cpt-title"
        (again)="read()"
      />
    } @else {
      <p class="hint">Reading…</p>
    }
    <app-leave [unsaved]="unsaved()" />
    <app-confirm />
  `,
})
export class CptPage {
  protected readonly when = when;
  private readonly api = inject(AdminApi);
  protected readonly account = inject(AccountService);
  protected readonly cpt = signal<Schemas['CptBody'] | null>(null);
  protected readonly failed = signal(false);
  /** Each action's message, beside its button. */
  protected readonly said = new Said();
  protected readonly mode = signal<'download' | 'upload'>('download');
  /** The places ticked and not saved yet; null while they are those saved. Another change on the page keeps them. */
  protected readonly channels = signal<Schemas['CptChannels'] | null>(null);
  protected readonly file = signal<File | null>(null);
  protected readonly year = signal(new Date().getFullYear());
  protected readonly removal = signal('');
  protected readonly firstEditionYear = firstEditionYear;
  protected readonly lastEditionYear = lastEditionYear();
  protected readonly checks = new FieldChecks((id) => {
    if (id === 'cpt-year') {
      return editionYearProblem(typed(id));
    }
    const file = this.file();
    if (file === null) {
      return 'Choose a file to upload.';
    }
    // The server refuses an empty file with the same message (UploadFormat.Read).
    return file.size === 0
      ? 'Upload a file of at most 50 MB.'
      : (sizeProblem(file, descriptionsMostBytes, 'Upload a file of at most 50 MB.') ??
          headerProblem(this.start()));
  });
  private readonly modifiers = viewChild(PaymentModifiers);
  /** Which rows are open: as the page is first read, those that wait for the Admin; from then on, as the Admin leaves them. */
  protected readonly open = {
    license: signal(false),
    places: signal(false),
    ai: signal(false),
    uploads: signal(false),
  };
  protected readonly modeNames = modeNames;
  protected readonly modeHints = modeHints;
  protected readonly uploadHeader = uploadHeader;
  protected readonly uploadGuide = uploadGuide;
  /** The chosen file's first bytes, read before it is sent, so a wrong header is caught at once. */
  private readonly start = signal<Uint8Array | null>(null);
  protected readonly destinationNames = destinationNames;
  protected readonly removalWords = removalWords;
  protected readonly serving = computed(() => {
    const serving = this.cpt()?.serving ?? {};
    return channelNames
      .filter((c) => serving[c.key] === true)
      .map((c) => c.text.split(',')[0])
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
   * The AI destinations whose line applies (CPT-05): Foundry when connected, MCP while its channel is on, web search
   * while web lookup is on. A line already allowed stays listed, so it can be withdrawn.
   */
  protected destinationsFor(cpt: Schemas['CptBody']): string[] {
    return ['foundry', 'mcp', 'web_search'].filter(
      (d) =>
        this.attested(cpt, d) !== undefined ||
        (d === 'foundry' && cpt.foundryConnected) ||
        (d === 'mcp' && cpt.channels.mcp === true) ||
        (d === 'web_search' && cpt.webLookupOn),
    );
  }

  protected attested(cpt: Schemas['CptBody'], destination: string): Schemas['AiLine'] | undefined {
    return cpt.ai.find((a) => a.destination === destination);
  }

  /** How many of the AI uses that apply are allowed. */
  protected allowed(cpt: Schemas['CptBody']): number {
    return this.destinationsFor(cpt).filter((d) => this.attested(cpt, d) !== undefined).length;
  }

  /** The editions uploaded, each year once, the newest first. */
  protected editions(cpt: Schemas['CptBody']): string {
    const years = [...new Set(cpt.uploads.map((u) => Number(u.editionYear)))].sort((a, b) => b - a);
    return years.length === 0
      ? 'No file yet.'
      : `${years.length === 1 ? 'Edition' : 'Editions'} ${years.join(', ')}.`;
  }

  protected accept(body: Schemas['AcceptanceBody']): void {
    this.change(
      this.api.accept(body),
      (cpt) => {
        const any = (places: Schemas['CptChannels']) =>
          channelNames.some((c) => places[c.key] === true);
        // The next step is in this row, so it opens; none closes.
        if (!any(cpt.serving)) {
          this.open.places.set(true);
        }
        if (this.allowed(cpt) < this.destinationsFor(cpt).length) {
          this.open.ai.set(true);
        }
        // Preselected for the Admin to review, as in setup, unless some are saved or ticked already (CPT-10, ADR 0067).
        if (!any(cpt.channels)) {
          this.channels.update((ticked) =>
            ticked !== null && any(ticked) ? ticked : everyChannel,
          );
          return 'License accepted. Now choose where CPT codes show, below, then save.';
        }
        const ticked = this.channels() ?? cpt.channels;
        if (channelNames.some((c) => (ticked[c.key] ?? false) !== (cpt.channels[c.key] ?? false))) {
          return (
            'License accepted. CPT codes show in the places saved before. Save places, below, to use the ones ticked now.' +
            mcpWaits(cpt)
          );
        }
        if (!any(cpt.serving)) {
          return 'License accepted.' + mcpWaits(cpt);
        }
        const waiting = this.destinationsFor(cpt).filter(
          (d) => this.attested(cpt, d) === undefined,
        );
        const ai = waiting.some((d) => d !== 'mcp')
          ? ' To let AI use them, confirm it under AI use of CPT content, below.'
          : '';
        return mcpWaits(cpt) === ''
          ? 'License accepted. CPT codes show in the places ticked below.' + ai
          : 'License accepted. CPT codes show in the other places ticked below.' +
              mcpWaits(cpt) +
              ai;
      },
      'accept',
    );
  }

  protected async withdraw(): Promise<void> {
    if (
      !(await this.confirm().ask(
        withdrawWords({
          id: 'ama',
          name: 'the CPT license',
          covers: 'CPT codes, modifiers and descriptions',
        }),
      ))
    ) {
      return;
    }
    this.change(
      this.api.withdraw(),
      'License withdrawn. CPT content stops being used now.',
      'force',
      ['cpt-accept'],
    );
  }

  protected saveChannels(): void {
    const channels = this.channels() ?? this.cpt()?.channels ?? {};
    this.change(
      this.api.channels(channels),
      (cpt) => {
        this.channels.set(null);
        if (mcpWaits(cpt) !== '') {
          this.open.ai.set(true);
        }
        return 'Places saved.' + mcpWaits(cpt);
      },
      'channels',
    );
  }

  /** Why the license accepted does not hold, with what to do: the server's words for an ended one only say when. */
  protected notInForce(why: string): string {
    return why.includes('accept') ? why : `${why} Accept it again to use CPT codes.`;
  }

  /** Who accepted the license, when, for what if that is not what is in force, and until when while it holds. */
  protected acceptedText(cpt: Schemas['CptBody']): string {
    const a = cpt.accepted;
    if (!a) {
      return '';
    }
    const use = a.purpose === cpt.mode ? '' : ` for ${modeNames[a.purpose] ?? a.purpose}`;
    const ends = a.endsOn && !cpt.withdrawn ? `; ends ${a.endsOn}` : '';
    return `Accepted by ${this.account.who(a.acceptedBy)} on ${when(a.acceptedAt)}${use}${ends}`;
  }

  private nowhere(cpt: Schemas['CptBody']): boolean {
    return !channelNames.some((c) => cpt.serving[c.key] === true);
  }

  /** When an AI use was last allowed here. */
  private allowedAt = 0;

  protected attest(cpt: Schemas['CptBody'], destination: string, ticked: boolean): void {
    if (!ticked) {
      this.said.set(`ai-${destination}`, 'Tick the statement above first, then Allow.');
      return;
    }
    this.change(
      this.api.attestAi(destination, cpt.aiStatements[destination] ?? ''),
      () => {
        this.allowedAt = Date.now();
        return 'AI use allowed.';
      },
      'ai-' + destination,
      [`ai-withdraw-${destination}`],
    );
  }

  protected withdrawAi(destination: string, event: Event): void {
    // Withdraw takes the place of Allow: the second press of a double click there does not undo the first.
    if ((event as PointerEvent).detail > 0 && Date.now() - this.allowedAt < 500) {
      return;
    }
    // A use that no longer applies goes with its card, so the heading above the cards takes the keyboard
    // and the status line under it says so.
    this.change(
      this.api.withdrawAi(destination),
      'AI use withdrawn.',
      'ai-' + destination,
      [`ai-check-${destination}`, 'cpt-ai'],
      (cpt) => (this.destinationsFor(cpt).includes(destination) ? 'ai-' + destination : 'ai'),
    );
  }

  /** Reads the chosen file's first line, then checks the file (DSN-09). */
  protected async pick(file: File | null): Promise<void> {
    this.file.set(file);
    this.start.set(null);
    if (file !== null) {
      this.start.set(new Uint8Array(await file.slice(0, 4096).arrayBuffer()));
    }
    this.checks.leave('cpt-file');
  }

  /** A file holding only the first line, to fill from the AMA file; made here, so nothing is stored. */
  protected downloadTemplate(): void {
    const url = URL.createObjectURL(
      new Blob([uploadHeader + '\r\n'], { type: 'text/csv;charset=utf-8' }),
    );
    const link = document.createElement('a');
    link.href = url;
    link.download = 'cpt-descriptions-template.csv';
    link.click();
    setTimeout(() => {
      URL.revokeObjectURL(url);
    });
  }

  protected upload(): void {
    const file = this.file();
    if (this.checks.all(['cpt-file', 'cpt-year']) && file) {
      this.change(this.api.upload(file, this.year()), `${file.name} uploaded.`, 'upload');
    }
  }

  protected remove(): void {
    this.change(this.api.remove(this.removal()), 'Removal asked for.', 'remove', [
      'cpt-remove-title',
    ]);
  }

  /**
   * Runs a change, saying what it did beside the button at `place`. When the change takes the button away, the first of
   * `next` on the page takes the keyboard; when it takes the place away, `placeAfter` says where the message goes.
   */
  private change(
    call: ReturnType<AdminApi['cpt']>,
    done: string | ((cpt: Schemas['CptBody']) => string),
    place: string,
    next: readonly string[] = [],
    placeAfter: (cpt: Schemas['CptBody']) => string = () => place,
  ): void {
    this.said.set(place, 'Saving…');
    call.subscribe({
      next: (cpt) => {
        this.show(cpt);
        this.modifiers()?.read();
        this.said.set(placeAfter(cpt), typeof done === 'string' ? done : done(cpt));
        focusLater(...next);
      },
      error: (error: unknown) => {
        this.said.set(place, refusal(error));
        this.reread((cpt) => {
          this.modifiers()?.read();
          // The license stopped holding since the page was read: what the License row now says, said here too.
          if (cpt.withdrawn && !['accept', 'force', 'remove'].includes(place)) {
            this.said.set(place, `Nothing was changed. ${this.notInForce(cpt.withdrawn)}`);
          }
        });
      },
    });
  }

  /** Reads the page's own state again after something was refused: it may have changed since the page was opened. */
  protected reread(then: (cpt: Schemas['CptBody']) => void = () => undefined): void {
    this.api.cpt().subscribe({
      next: (cpt) => {
        this.show(cpt);
        then(cpt);
      },
      // The refusal already says what matters; the rows stay as they were read.
      error: () => undefined,
    });
  }

  /** What leaving the page would drop. */
  protected readonly unsaved = computed(() => {
    const [cpt, ticked] = [this.cpt(), this.channels()];
    const places =
      cpt !== null &&
      cpt.mode !== 'none' &&
      ticked !== null &&
      channelNames.some((c) => (ticked[c.key] ?? false) !== (cpt.channels[c.key] ?? false));
    return [
      ...(places ? ['Where CPT codes show'] : []),
      ...(this.modifiers()?.changed() === true ? ['Payment modifiers and code lists'] : []),
    ];
  });
  readonly leave = viewChild.required(Leave);
  // Its own, not the one inside Leave, which a view query does not reach.
  private readonly confirm = viewChild.required(Confirm);

  private show(cpt: Schemas['CptBody']): void {
    if (this.cpt() === null) {
      this.open.license.set(cpt.mode === 'none');
      this.open.places.set(cpt.mode !== 'none' && this.nowhere(cpt));
      this.open.uploads.set(cpt.mode === 'upload' && cpt.uploads.length === 0);
    }
    this.cpt.set(cpt);
    if (cpt.chosen === 'download' || cpt.chosen === 'upload') {
      this.mode.set(cpt.chosen);
    }
  }
}
