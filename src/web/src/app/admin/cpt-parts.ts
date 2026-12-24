import { Component, computed, effect, input, output, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { docsLink } from '../shared/docs';
import { when } from '../shared/when';
import { FieldChecks, endsOnProblem } from '../shared/field-checks';

type Channels = Schemas['CptChannels'];

/** Each channel that can serve Level I content (CPT-10), in the order the screens show them. */
export const channelNames: readonly { readonly key: keyof Channels; readonly text: string }[] = [
  { key: 'web', text: 'Web app' },
  { key: 'rest', text: 'REST API, for clients other than the web app' },
  { key: 'exports', text: 'Bulk results and exports' },
  { key: 'archivedFiles', text: 'Archived file downloads' },
  { key: 'mcp', text: 'MCP server, which also needs the AI use statement for MCP' },
];

/** The channels that start selected for an Admin who accepts the CPT license to review (CPT-10, ADR 0067). */
export const everyChannel: Channels = {
  web: true,
  rest: true,
  exports: true,
  archivedFiles: true,
  mcp: true,
};

/** Each CPT content mode (CPT-01 to CPT-03), named by what it includes. */
export const modeNames: Readonly<Record<string, string>> = {
  download: 'CPT codes from CMS files',
  none: 'No CPT codes',
  upload: 'CPT codes from CMS files and your own AMA file',
};

/** The first line of an uploaded description file, as the server requires it (UploadFormat.Read). */
export const uploadHeader = 'code,type,description';

/** How to make the upload file from an AMA data file. */
export const uploadGuide = docsLink('data-licensing.md#uploading-ama-descriptions');

/**
 * The server's first-line check (UploadFormat.Read), with its messages, on the file's first bytes: UTF-8 text whose
 * first line that is not blank holds the three column names, each perhaps in double quotes, after an optional byte
 * order mark. Lines may end in CR LF, LF or CR. Null while the bytes are not read yet.
 */
export function headerProblem(start: Uint8Array | null): string | null {
  if (start === null) {
    return null;
  }
  let text: string;
  try {
    // Streamed, so a character the first bytes cut in two is not taken for a wrong one.
    text = new TextDecoder('utf-8', { fatal: true }).decode(start, { stream: true });
  } catch {
    return 'The file is not UTF-8 text.';
  }
  const line =
    text
      .replace(/^\uFEFF/, '')
      .split(/\r\n|\r|\n/)
      .find((l) => l !== '') ?? '';
  const names = line.split(',').map((n) => n.replace(/^"(.*)"$/, '$1'));
  return names.join(',') === uploadHeader ? null : `The first line must be ${uploadHeader}.`;
}

/** What each mode includes and what it needs, said where it is chosen; each page says where the upload happens. */
export const modeHints: Readonly<Record<string, string>> = {
  download:
    'Downloads the CPT codes and descriptions in CMS’s own pricing files, such as the physician fee schedule. Needs the AMA license that CMS shows, accepted below.',
  none: 'Prices HCPCS Level II codes only, such as drugs, supplies, equipment and ambulance services. Needs no license.',
  upload:
    'The same, plus descriptions from a CPT data file you license from the AMA, converted to a simple comma-separated file. Prices still come from CMS files.',
};

export const destinationNames: Readonly<Record<string, string>> = {
  foundry: 'Microsoft Foundry models',
  mcp: 'MCP clients',
  web_search: 'Web search',
};

/**
 * CMS's license text, verbatim, and the statements an Admin confirms for a mode (CPT-04). Accept is offered only when
 * every statement is ticked; Breaking B never accepts on anyone's behalf.
 */
@Component({
  selector: 'app-license-form',
  styleUrl: './admin.scss',
  template: `
    @if (cpt().license; as license) {
      <h3>CMS’s license text</h3>
      <p class="hint">
        As read from <span class="mono">{{ license.sourceUrl }}</span> on
        {{ when(license.lastReadAt) }}.
      </p>
      <p>
        These terms are between you and the American Medical Association (AMA). Breaking B records
        who accepted them, when, and which text.
      </p>
      <pre tabindex="0" aria-label="CMS's license text">{{ license.body }}</pre>
      <fieldset>
        <legend>Confirm each statement</legend>
        @for (statement of statements(); track $index) {
          <div class="check">
            <input
              type="checkbox"
              [id]="'statement-' + mode() + '-' + $index"
              [checked]="ticked()[$index]"
              (change)="tick($index, $any($event.target).checked)"
            />
            <label [for]="'statement-' + mode() + '-' + $index">{{ statement }}</label>
          </div>
        }
      </fieldset>
      <div class="field">
        <label [for]="endsId()">License end date, only if the license states one</label>
        <input
          type="date"
          [id]="endsId()"
          [attr.aria-invalid]="checks.error(endsId()) ? true : null"
          [attr.aria-describedby]="checks.describedBy(endsId())"
          (input)="endsOn.set($any($event.target).value); checks.typed(endsId())"
          (change)="endsOn.set($any($event.target).value)"
          (blur)="checks.leave(endsId())"
        />
        @if (checks.error(endsId()); as message) {
          <p class="error" [id]="endsId() + '-error'">{{ message }}</p>
        }
      </div>
      <button
        type="button"
        class="primary"
        [attr.aria-disabled]="!complete()"
        (click)="send(license)"
      >
        {{ action() }}
      </button>
    } @else {
      <p class="hint">
        Breaking B has not read CMS’s license text yet. It reads it at the next data check; come
        back then.
      </p>
    }
  `,
})
export class LicenseForm {
  protected readonly when = when;
  readonly cpt = input.required<Schemas['CptBody']>();
  readonly mode = input.required<'download' | 'upload'>();
  readonly action = input('Accept the license');
  readonly accepted = output<Schemas['AcceptanceBody']>();
  protected readonly statements = computed(() => this.cpt().statements[this.mode()] ?? []);
  protected readonly ticked = signal<readonly boolean[]>([]);
  protected readonly endsOn = signal('');
  protected readonly endsId = computed(() => 'ends-' + this.mode());
  protected readonly checks = new FieldChecks(() => endsOnProblem(this.endsOn()));
  protected readonly complete = computed(
    () => this.statements().length > 0 && this.statements().every((_, i) => this.ticked()[i]),
  );

  constructor() {
    // A new mode or text starts unticked.
    effect(() => {
      this.ticked.set(this.statements().map(() => false));
    });
  }

  protected tick(index: number, on: boolean): void {
    this.ticked.update((t) => t.map((v, i) => (i === index ? on : v)));
  }

  protected send(license: Schemas['LicenseText']): void {
    if (!this.complete() || !this.checks.all([this.endsId()])) {
      return;
    }
    this.accepted.emit({
      mode: this.mode(),
      textSha256: license.sha256,
      confirmed: [...this.statements()],
      endsOn: this.endsOn() || null,
    });
  }
}

/** The channels that serve Level I content (CPT-10). */
@Component({
  selector: 'app-channels-form',
  styleUrl: './admin.scss',
  template: `
    <fieldset>
      <legend>Show CPT codes and descriptions in</legend>
      @for (c of channelNames; track c.key) {
        <div class="check">
          <input
            type="checkbox"
            [id]="'channel-' + c.key"
            [checked]="chosen()[c.key] === true"
            (change)="set(c.key, $any($event.target).checked)"
          />
          <label [for]="'channel-' + c.key">{{ c.text }}</label>
        </div>
      }
    </fieldset>
  `,
})
export class ChannelsForm {
  readonly channels = input.required<Channels>();
  readonly changed = output<Channels>();
  protected readonly channelNames = channelNames;
  protected readonly chosen = signal<Channels>({});

  constructor() {
    effect(() => {
      this.chosen.set({ ...this.channels() });
    });
  }

  protected set(key: keyof Channels, on: boolean): void {
    this.chosen.update((c) => ({ ...c, [key]: on }));
    this.changed.emit(this.chosen());
  }
}
