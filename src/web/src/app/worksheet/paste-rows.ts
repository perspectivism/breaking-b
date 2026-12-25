import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { CsvExample } from '../shared/csv-example';
import { focusLater } from '../shared/focus-later';
import { linesOf } from '../results/view';
import { Status } from '../shared/status';
import { type LineDraft, mostLines } from './model';
import type * as Rows from './rows';

/**
 * **Paste rows** and **Import CSV** (WS-05): the text is read in the browser and shown as a read-only preview with
 * row numbers, column letters and each cell's error; only rows with no error are added, and only after the user
 * confirms. Unrecognized columns are dropped here and never sent.
 */
@Component({
  selector: 'app-paste-rows',
  imports: [CsvExample, Status],
  styleUrl: './paste-rows.scss',
  template: `
    <dialog #dialog aria-labelledby="paste-heading" (close)="closed()">
      <!-- Built when it is opened, not with the page (DSN-04). -->
      @if (opened()) {
        <h2 id="paste-heading">{{ source() === 'file' ? 'Import CSV' : 'Paste rows' }}</h2>
        @if (source() === 'paste') {
          <label for="paste-text"
            >Rows copied from a spreadsheet, with the column names in the first row</label
          >
          <textarea
            id="paste-text"
            rows="6"
            spellcheck="false"
            [value]="text()"
            (input)="text.set($any($event.target).value)"
          ></textarea>
        } @else {
          <input
            #file
            id="import-file"
            type="file"
            accept=".csv,text/csv"
            class="visually-hidden"
            tabindex="-1"
            aria-hidden="true"
            (change)="picked($event)"
          />
          <p class="chosen">
            <button type="button" [class.primary]="!parsed()" (click)="file.click()">
              {{ fileName() ? 'Choose another file' : 'Choose CSV file' }}
            </button>
            {{ fileName() }}
          </p>
        }
        <!-- What the rows should look like, until there are some to show. -->
        @if (!parsed() || parsed()?.problem) {
          <app-csv-example [date]="date()" />
        }
        @if (parsed(); as p) {
          @if (p.problem) {
            <p role="alert">
              <app-status kind="critical">{{ p.problem }}</app-status>
            </p>
          } @else {
            <div class="scroll" tabindex="0" role="region" aria-label="Preview">
              <table>
                <caption class="visually-hidden">
                  Preview of the rows
                </caption>
                <thead>
                  <tr>
                    <th scope="col">Row</th>
                    @for (c of keptColumns(); track c.letter) {
                      <th scope="col">{{ c.letter }} {{ c.header }}</th>
                    }
                    <th scope="col">Check</th>
                  </tr>
                </thead>
                <tbody>
                  @for (row of p.rows; track row.number) {
                    <tr [class.failed]="!row.line">
                      <th scope="row">{{ row.number }}</th>
                      @for (cell of row.cells; track cell.letter) {
                        <td [class.failed]="cell.error">{{ cell.text }}</td>
                      }
                      <td>
                        @if (row.line) {
                          <app-status kind="neutral">OK</app-status>
                        } @else {
                          @for (cell of row.cells; track cell.letter) {
                            @if (cell.error) {
                              <p>
                                <app-status kind="critical">{{ cell.letter }}</app-status>
                                {{ cell.error }}
                              </p>
                            }
                          }
                        }
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <p>
              Kept: {{ summary().kept.join(', ') }}.
              @if (summary().dropped.length > 0) {
                Dropped, never sent: {{ summary().dropped.join(', ') }}.
              }
            </p>
            @if (capped()) {
              <p>
                A worksheet prices at most {{ most }} lines, so only the first
                {{ adding().length }} are added.
              </p>
            }
            <p class="hint">Imported lines are lost if you reload this page.</p>
          }
        }
        <div class="actions">
          <button type="button" (click)="dialog.close()">Cancel</button>
          @if (source() === 'paste' || parsed()) {
            <button
              type="button"
              class="primary"
              [attr.aria-disabled]="adding().length === 0"
              (click)="add()"
            >
              Add {{ linesOf(adding().length, parsed()?.rows?.length ?? 0) }}
            </button>
          }
        </div>
      }
    </dialog>
  `,
})
export class PasteRows {
  /** The date of service for rows without one. */
  readonly date = input.required<string>();
  /** Whether that date came from an upload, so rows that take it are marked too (WS-05). */
  readonly dateMarked = input(false);
  /** How many lines the worksheet already has. */
  readonly existing = input.required<number>();
  readonly added = output<LineDraft[]>();

  protected readonly opened = signal(false);
  private readonly injector = inject(Injector);
  protected readonly most = mostLines;
  protected readonly linesOf = linesOf;
  protected readonly source = signal<'paste' | 'file'>('paste');
  protected readonly text = signal('');
  protected readonly fileName = signal('');
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  /** The spreadsheet reader comes with the first paste or file, not with the page (DSN-04). */
  private readonly reader = signal<typeof Rows | null>(null);

  protected readonly parsed = computed(() =>
    this.text().trim() === ''
      ? null
      : (this.reader()?.parseRows(this.text(), this.date(), this.dateMarked()) ?? null),
  );
  protected readonly keptColumns = computed(() =>
    (this.parsed()?.columns ?? []).filter((c) => c.kept),
  );
  protected readonly summary = computed(
    () => this.reader()?.columnSummary(this.parsed()?.columns ?? []) ?? { kept: [], dropped: [] },
  );
  private readonly valid = computed(() =>
    (this.parsed()?.rows ?? []).flatMap((r) => (r.line ? [r.line] : [])),
  );
  protected readonly adding = computed(() =>
    this.valid().slice(0, Math.max(0, mostLines - this.existing())),
  );
  protected readonly capped = computed(() => this.adding().length < this.valid().length);

  /** Opens the dialog for a paste. */
  paste(): void {
    this.source.set('paste');
    this.text.set('');
    void this.read();
    this.show();
  }

  /** Opens the dialog to choose a CSV file, which first shows what one looks like. */
  import(): void {
    this.source.set('file');
    this.text.set('');
    this.fileName.set('');
    void this.read();
    this.show();
  }

  /** Shows the chosen file's rows; the file is read here and never uploaded. */
  protected async picked(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (file) {
      await this.read();
      const text = await file.text();
      this.fileName.set(file.name);
      this.text.set(text);
    }
  }

  private show(): void {
    this.opened.set(true);
    // Once its content is there, so focus lands in it.
    afterNextRender(
      () => {
        if (!this.dialog().nativeElement.open) {
          this.dialog().nativeElement.showModal();
        }
      },
      { injector: this.injector },
    );
  }

  private async read(): Promise<void> {
    if (this.reader() === null) {
      this.reader.set(await import('./rows'));
    }
  }

  protected add(): void {
    if (this.adding().length > 0) {
      this.added.emit(this.adding());
      this.dialog().nativeElement.close();
      focusLater('code-search');
    }
  }

  protected closed(): void {
    this.opened.set(false);
    this.text.set('');
  }
}
