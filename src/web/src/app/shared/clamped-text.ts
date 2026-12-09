import {
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';

/**
 * Long text cut to a few lines, with Show more when it is cut (DESC-04). Screen readers read the full text either
 * way; the button only changes what is drawn.
 */
@Component({
  selector: 'app-clamped-text',
  styleUrl: './clamped-text.scss',
  template: `
    <span #body class="body" [class.clamped]="!open()">{{ text() }}</span>
    @if (cut() || open()) {
      <button type="button" class="link" [attr.aria-expanded]="open()" (click)="open.set(!open())">
        {{ open() ? 'Show less' : 'Show more' }}
      </button>
    }
  `,
})
export class ClampedText {
  readonly text = input.required<string>();
  protected readonly open = signal(false);
  /** Whether the text is longer than the lines shown. */
  protected readonly cut = signal(false);
  private readonly body = viewChild.required<ElementRef<HTMLElement>>('body');

  constructor() {
    const destroyed = inject(DestroyRef);
    afterNextRender(() => {
      const element = this.body().nativeElement;
      const measure = (): void => {
        if (!this.open()) {
          this.cut.set(element.scrollHeight > element.clientHeight + 1);
        }
      };
      const observer = new ResizeObserver(measure);
      observer.observe(element);
      measure();
      destroyed.onDestroy(() => {
        observer.disconnect();
      });
    });
  }
}
