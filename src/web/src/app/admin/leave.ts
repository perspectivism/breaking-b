import { Component, DestroyRef, ElementRef, effect, inject, input, viewChild } from '@angular/core';
import type { CanDeactivateFn } from '@angular/router';
import { Leaving } from '../core/leaving';

/** Asks before a page that holds changes not saved is left, which would drop them (DSN-09). */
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
      <h2 id="leave-heading">Leave without saving?</h2>
      <p id="leave-text">
        Not saved yet: {{ unsaved().join(', ') }}. Leaving drops what you typed.
      </p>
      <div class="actions">
        <button type="button" (click)="answer(false)">Stay on this page</button>
        <button type="button" class="primary" (click)="answer(true)">Leave without saving</button>
      </div>
    </dialog>
  `,
})
export class Leave {
  /** What the page holds that is not saved, by the names its rows show. */
  readonly unsaved = input.required<readonly string[]>();
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private waiting: ((leave: boolean) => void) | null = null;

  constructor() {
    inject(DestroyRef).onDestroy(inject(Leaving).opened(() => this.ask()));
    // A save that lands while the question shows answers it: nothing would be lost any more.
    effect(() => {
      if (this.unsaved().length === 0 && this.waiting) {
        this.answer(true);
      }
    });
  }

  /** Whether the page may be left: at once when nothing would be lost, otherwise as the person answers. */
  ask(): boolean | Promise<boolean> {
    if (this.unsaved().length === 0) {
      return true;
    }
    // A second way out while the question shows, such as Back, takes its place.
    this.waiting?.(false);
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
