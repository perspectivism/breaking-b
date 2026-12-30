import {
  Component,
  ElementRef,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { Router } from '@angular/router';
import { Api, type Schemas } from '../api/api';
import { DescriptionPreference } from '../core/descriptions';
import { Sparkles } from '../shared/sparkles';
import { WorksheetStore } from '../worksheet/worksheet-store';
import { LookupPanel } from './lookup-panel';

/**
 * **Not listed? Find the code with AI** from search (AI-04): the words, which can be changed, with what is sent said
 * beside them. Its one button approves and runs the lookup, and up to five candidate codes follow. A candidate
 * Breaking B already knows keeps its local description; adding one puts it in the worksheet, where it is priced from
 * Medicare data only.
 */
@Component({
  selector: 'app-phrase-lookup',
  imports: [LookupPanel, Sparkles],
  styleUrl: './phrase-lookup.scss',
  template: `
    <dialog #dialog aria-labelledby="phrase-heading" (close)="done.emit()">
      <h2 id="phrase-heading"><app-sparkles />Find a code with AI</h2>
      <label for="phrase-text">Describe the service or item</label>
      <input
        id="phrase-text"
        type="text"
        maxlength="200"
        aria-describedby="phrase-sent"
        [value]="phrase()"
        (input)="edit($any($event.target).value)"
      />
      <p class="hint" id="phrase-sent">
        Looks for matching codes in your loaded data first. If none match, it searches the web,
        which Microsoft charges for. Your words, the year {{ year() }} and possible matching codes
        are sent to Microsoft Foundry.
        @if (backend(); as b) {
          <a [href]="b.terms" target="_blank" rel="noopener noreferrer">Web search terms</a>
        }
      </p>
      @if (items(); as items) {
        <app-lookup-panel
          [items]="items"
          [approved]="true"
          [known]="known()"
          (candidate)="add($event)"
        />
      }
      <div class="actions">
        <button type="button" (click)="dialog.close()">{{ items() ? 'Close' : 'Cancel' }}</button>
        @if (!items()) {
          <button
            type="button"
            class="primary"
            [disabled]="phrase().trim() === ''"
            (click)="search()"
          >
            Find codes
          </button>
        }
      </div>
    </dialog>
  `,
})
export class PhraseLookup {
  /** The words typed in search, the date searched and the codes it found. */
  readonly start = input.required<{
    readonly phrase: string;
    readonly date: string;
    readonly items: readonly Schemas['SearchItem'][];
  }>();
  /** The dialog closed. */
  readonly done = output();
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private readonly api = inject(Api);
  private readonly worksheet = inject(WorksheetStore);
  private readonly descriptions = inject(DescriptionPreference);
  private readonly router = inject(Router);
  protected readonly phrase = signal('');
  protected readonly year = computed(() => this.start().date.slice(0, 4));
  /** The search backend and its terms. */
  protected readonly backend = signal<Schemas['LookupBackendBody'] | null>(null);
  /** The lookup that was approved; cleared when the words change, so that they need approval again. */
  protected readonly items = signal<readonly Schemas['LookupItemBody'][] | null>(null);
  /** The codes search found, by code: a candidate with a known code keeps its local data. */
  protected readonly known = computed(
    () => new Map(this.start().items.map((i) => [i.code, this.descriptions.primary(i)])),
  );

  constructor() {
    // Loaded only when Find the code with AI is chosen: it opens as soon as it is shown.
    afterNextRender(() => {
      this.phrase.set(this.start().phrase.slice(0, 200));
      this.dialog().nativeElement.showModal();
      // Without approval, this only says who searches and under which terms; nothing is sent to Foundry.
      this.api.lookup({ approved: false, request: null, items: this.asked() }).subscribe({
        next: (preview) => {
          this.backend.set(preview.backend);
        },
        error: () => {
          // The search itself says what is wrong.
        },
      });
    });
  }

  protected edit(text: string): void {
    this.phrase.set(text);
    this.items.set(null);
  }

  protected search(): void {
    this.items.set(this.asked());
  }

  private asked(): Schemas['LookupItemBody'][] {
    return [
      {
        line: 'search',
        phrase: this.phrase().trim(),
        fields: ['code'],
        dateOfService: this.start().date,
      },
    ];
  }

  protected add(code: string): void {
    const item = this.start().items.find((i) => i.code === code);
    if (item) {
      this.worksheet.addFromSearch(item);
    } else {
      this.worksheet.addCode(code);
    }
    this.dialog().nativeElement.close();
    if (this.router.url !== '/') {
      void this.router.navigateByUrl('/');
    }
  }
}
