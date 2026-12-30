import { Component, ElementRef, signal, viewChild } from '@angular/core';

/** A question's words: what happens, and what each button does. */
export interface ConfirmWords {
  readonly heading: string;
  readonly text: string;
  readonly stay: string;
  readonly go: string;
}

let made = 0;

/** Asks before something that is hard to undo (DSN-09). The button that changes nothing comes first, with the focus. */
@Component({
  selector: 'app-confirm',
  styleUrl: './admin.scss',
  template: `
    <dialog
      #dialog
      class="confirm"
      [attr.aria-labelledby]="id + '-heading'"
      [attr.aria-describedby]="id + '-text'"
      (close)="answer(false)"
    >
      <h2 [id]="id + '-heading'">{{ words()?.heading }}</h2>
      <p [id]="id + '-text'">{{ words()?.text }}</p>
      <div class="actions">
        <button type="button" (click)="answer(false)">{{ words()?.stay }}</button>
        <button type="button" class="primary" (click)="answer(true)">{{ words()?.go }}</button>
      </div>
    </dialog>
  `,
})
export class Confirm {
  /** Its own on a page that also asks before it is left. */
  protected readonly id = `ask-${String(++made)}`;
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  protected readonly words = signal<ConfirmWords | null>(null);
  private waiting: ((go: boolean) => void) | null = null;

  /** Whether what the words name may happen, as the person answers. */
  ask(words: ConfirmWords): Promise<boolean> {
    // Another question while one shows, such as a second way out of a page, takes its place.
    this.waiting?.(false);
    this.words.set(words);
    return new Promise((resolve) => {
      this.waiting = resolve;
      if (!this.dialog().nativeElement.open) {
        this.dialog().nativeElement.showModal();
      }
    });
  }

  /** Answers the question that shows, if any, and closes it. */
  answer(go: boolean): void {
    const waiting = this.waiting;
    this.waiting = null;
    this.dialog().nativeElement.close();
    waiting?.(go);
  }
}
