import { Component, DestroyRef, effect, inject, input, viewChild } from '@angular/core';
import type { CanDeactivateFn } from '@angular/router';
import { Leaving } from '../core/leaving';
import { Confirm } from './confirm';
import type { ConfirmWords } from './confirm';

/** Asks before a page that holds changes not saved is left, or before something else drops them (DSN-09). */
@Component({
  selector: 'app-leave',
  imports: [Confirm],
  host: { '(window:beforeunload)': 'warn($event)' },
  template: `<app-confirm />`,
})
export class Leave {
  /** What the page holds that is not saved, by the names its rows show. */
  readonly unsaved = input.required<readonly string[]>();
  private readonly confirm = viewChild(Confirm);

  constructor() {
    inject(DestroyRef).onDestroy(inject(Leaving).opened(() => this.ask()));
    // A save that lands while the question shows answers it: nothing would be lost any more.
    effect(() => {
      if (this.unsaved().length === 0) {
        this.confirm()?.answer(true);
      }
    });
  }

  /**
   * Whether the page may be left, or what the words name may happen: at once when nothing would be lost, otherwise as the
   * person answers.
   */
  ask(words: ConfirmWords | null = null): boolean | Promise<boolean> {
    const confirm = this.confirm();
    if (this.unsaved().length === 0 || !confirm) {
      return true;
    }
    return confirm.ask(
      words ?? {
        heading: 'Leave without saving?',
        text: `Not saved yet: ${this.unsaved().join(', ')}. Leaving drops what you typed.`,
        stay: 'Stay on this page',
        go: 'Leave without saving',
      },
    );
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
