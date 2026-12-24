import { Component, input, signal } from '@angular/core';

/** Text to take elsewhere, such as a command, with a button that copies it and says so beside it. */
@Component({
  selector: 'app-copy-text',
  styles: `
    :host {
      display: block;
      margin-block: var(--space-2);
    }

    pre {
      margin: 0 0 var(--space-2);
      padding: var(--space-3);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-card);
      background: var(--color-surface);
      font-family: var(--font-mono);
      font-size: var(--font-size-small);
      white-space: pre-wrap;
      overflow-wrap: anywhere;
    }

    pre.words {
      font-family: inherit;
      font-size: inherit;
    }

    .row {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2) var(--space-3);
      align-items: center;
    }

    p {
      margin: 0;
      color: var(--color-text-secondary);
    }
  `,
  template: `
    <pre [class.words]="words()">{{ text() }}</pre>
    <div class="row">
      <button type="button" [attr.aria-label]="'Copy ' + name()" (click)="copy()">Copy</button>
      <p role="status">{{ said() }}</p>
    </div>
  `,
})
export class CopyText {
  readonly text = input.required<string>();
  /** What it is, for a screen reader: "Copy" and then this. */
  readonly name = input.required<string>();
  /** Ordinary words, not a command or an address. */
  readonly words = input(false);
  protected readonly said = signal('');

  protected async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.text());
      this.said.set('Copied.');
    } catch {
      this.said.set('Could not copy. Select the text and copy it yourself.');
    }
  }
}
