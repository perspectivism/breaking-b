import {
  Component,
  ElementRef,
  afterNextRender,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { Router } from '@angular/router';
import type { Schemas } from '../api/api';
import { DescriptionPreference } from '../core/descriptions';
import { WorksheetStore } from '../worksheet/worksheet-store';
import { LookupPanel } from './lookup-panel';

/**
 * **Search with Foundry · Paid lookup** from search (AI-04): the phrase, editable before anything is sent, then the
 * preview and, once approved, up to five candidate codes below the local matches. A candidate Breaking B already
 * knows keeps its local description; adding one puts it in the worksheet, where it is priced from Medicare data only.
 */
@Component({
  selector: 'app-phrase-lookup',
  imports: [LookupPanel],
  styleUrl: './phrase-lookup.scss',
  template: `
    <dialog #dialog aria-labelledby="phrase-heading" (close)="done.emit()">
      <h2 id="phrase-heading">Search with Foundry</h2>
      <p class="hint">
        A paid lookup. Codes found on the web are leads: a code is priced only when Medicare data
        for the date has it.
      </p>
      @if (local().length > 0) {
        <h3 id="phrase-local">From Medicare data</h3>
        <ul class="local" aria-labelledby="phrase-local">
          @for (item of local(); track item.code) {
            <li>
              <span class="code">{{ item.code }}</span>
              {{ descriptions.primary(item) }}
              <button type="button" (click)="addLocal(item)">
                Add {{ item.code }} to the worksheet
              </button>
            </li>
          }
        </ul>
      }
      <label for="phrase-text">The service, in words</label>
      <input
        id="phrase-text"
        type="text"
        maxlength="200"
        [value]="phrase()"
        (input)="edit($any($event.target).value)"
      />
      @if (items(); as items) {
        <app-lookup-panel
          [items]="items"
          [known]="known()"
          (closed)="dialog.close()"
          (candidate)="add($event)"
        />
      } @else {
        <div class="actions">
          <button
            type="button"
            class="primary"
            [disabled]="phrase().trim() === ''"
            (click)="preview()"
          >
            Preview what is sent
          </button>
          <button type="button" (click)="dialog.close()">Cancel</button>
        </div>
      }
    </dialog>
  `,
})
export class PhraseLookup {
  /** The words typed in search, the date searched and the local matches, which stay first. */
  readonly start = input.required<{
    readonly phrase: string;
    readonly date: string;
    readonly items: readonly Schemas['SearchItem'][];
  }>();
  /** The dialog closed. */
  readonly done = output();
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private readonly worksheet = inject(WorksheetStore);
  protected readonly descriptions = inject(DescriptionPreference);
  private readonly router = inject(Router);
  protected readonly phrase = signal('');
  protected readonly date = signal('');
  /** The lookup the preview is for; cleared when the phrase changes, so a new preview is needed. */
  protected readonly items = signal<readonly Schemas['LookupItemBody'][] | null>(null);
  /** The local matches, by code: a candidate with a known code keeps its local data. */
  protected readonly known = signal<ReadonlyMap<string, string>>(new Map());
  /** The local matches from search, shown first and kept visible (AI-04). */
  protected readonly local = signal<readonly Schemas['SearchItem'][]>([]);

  constructor() {
    // Loaded only when Search with Foundry is chosen: it opens as soon as it is shown.
    afterNextRender(() => {
      const { phrase, date, items } = this.start();
      this.phrase.set(phrase.slice(0, 200));
      this.date.set(date);
      this.local.set(items);
      this.known.set(new Map(items.map((i) => [i.code, this.descriptions.primary(i)])));
      this.dialog().nativeElement.showModal();
    });
  }

  protected edit(text: string): void {
    this.phrase.set(text);
    this.items.set(null);
  }

  protected preview(): void {
    this.items.set([
      {
        line: 'search',
        phrase: this.phrase().trim(),
        fields: ['code'],
        dateOfService: this.date(),
      },
    ]);
  }

  protected add(finding: Schemas['FindingBody']): void {
    const item = this.local().find((i) => i.code === finding.code);
    if (item) {
      this.addLocal(item);
      return;
    }
    this.worksheet.addCode(finding.code);
    this.finish();
  }

  protected addLocal(item: Schemas['SearchItem']): void {
    this.worksheet.addFromSearch(item);
    this.finish();
  }

  private finish(): void {
    this.dialog().nativeElement.close();
    if (this.router.url !== '/') {
      void this.router.navigateByUrl('/');
    }
  }
}
