import {
  Component,
  DestroyRef,
  ElementRef,
  computed,
  effect,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import type { CanDeactivateFn } from '@angular/router';
import { Leaving } from '../core/leaving';

/** The question's words, for something other than leaving the page: what happens, and what each button does. */
export interface LeaveWords {
  readonly heading: string;
  readonly text: string;
  readonly stay: string;
  readonly go: string;
}

/** Asks before a page that holds changes not saved is left, or before something else drops them (DSN-09). */
@Component({
  selector: 'app-leave',
  styleUrl: './admin.scss',
  host: { '(window:beforeunload)': 'warn($event)' },
  template: `
    <dialog
      #dialog
      class="confirm"
      aria-labelledby="leave-heading"
      aria-describedby="leave-text"
      (close)="answer(false)"
    >
      <h2 id="leave-heading">{{ words().heading }}</h2>
      <p id="leave-text">{{ words().text }}</p>
      <div class="actions">
        <button type="button" (click)="answer(false)">{{ words().stay }}</button>
        <button type="button" class="primary" (click)="answer(true)">{{ words().go }}</button>
      </div>
    </dialog>
  `,
})
export class Leave {
  /** What the page holds that is not saved, by the names its rows show. */
  readonly unsaved = input.required<readonly string[]>();
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private waiting: ((leave: boolean) => void) | null = null;
  private readonly asked = signal<LeaveWords | null>(null);
  protected readonly words = computed<LeaveWords>(
    () =>
      this.asked() ?? {
        heading: 'Leave without saving?',
        text: `Not saved yet: ${this.unsaved().join(', ')}. Leaving drops what you typed.`,
        stay: 'Stay on this page',
        go: 'Leave without saving',
      },
  );

  constructor() {
    inject(DestroyRef).onDestroy(inject(Leaving).opened(() => this.ask()));
    // A save that lands while the question shows answers it: nothing would be lost any more.
    effect(() => {
      if (this.unsaved().length === 0 && this.waiting) {
        this.answer(true);
      }
    });
  }

  /**
   * Whether the page may be left, or what the words name may happen: at once when nothing would be lost, otherwise as the
   * person answers.
   */
  ask(words: LeaveWords | null = null): boolean | Promise<boolean> {
    if (this.unsaved().length === 0) {
      return true;
    }
    // A second way out while the question shows, such as Back, takes its place.
    this.waiting?.(false);
    this.asked.set(words);
    return new Promise((resolve) => {
      this.waiting = resolve;
      if (!this.dialog().nativeElement.open) {
        this.dialog().nativeElement.showModal();
      }
    });
  }

  protected answer(leave: boolean): void {
    const waiting = this.waiting;
    this.waiting = null;
    this.dialog().nativeElement.close();
    waiting?.(leave);
  }

  protected warn(event: Event): void {
    if (this.unsaved().length > 0) {
      event.preventDefault();
    }
  }
}

/** A route's guard for a page that holds typed changes. */
export const mayLeave: CanDeactivateFn<{ readonly leave: () => Leave }> = (page) =>
  page.leave().ask();
