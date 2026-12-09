import { Component, ElementRef, computed, inject, input, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { GlossaryService, anchor } from '../core/glossary';

let next = 0;

/**
 * A glossary term in text (GLOS-03, EXP-04): subtly underlined; a tap, a click or keyboard focus opens its
 * popover, with the full name, one sentence, the CMS source and the glossary entry. Nothing opens on hover.
 */
@Component({
  selector: 'app-term',
  imports: [RouterLink],
  styleUrl: './term.scss',
  template: `
    <button
      #trigger
      type="button"
      class="term"
      [attr.popovertarget]="id"
      [attr.aria-describedby]="fullName() ? id + '-name' : null"
      (focus)="focused($event)"
    >
      <ng-content />
    </button>
    <div
      #panel
      popover="auto"
      class="popover"
      role="dialog"
      [id]="id"
      [attr.aria-label]="term()"
      (toggle)="placed($event)"
      (focusout)="left($event)"
    >
      @if (entry(); as e) {
        <p class="name">
          <strong>{{ e.term }}</strong>
          @if (fullName(); as name) {
            <span [id]="id + '-name'">{{ name }}</span>
          }
        </p>
        <p>{{ e.definition }}</p>
        <p class="links">
          @if (e.sources[0]; as source) {
            <a [href]="source.url" rel="noopener noreferrer" target="_blank">CMS source</a>
          }
          <a routerLink="/glossary" [fragment]="slug()" (click)="close()">Full entry</a>
        </p>
      } @else {
        <p>{{ term() }}: the glossary is not available right now.</p>
      }
    </div>
  `,
})
export class Term {
  readonly term = input.required<string>();
  protected readonly id = `term-${String(next++)}`;
  protected readonly entry = computed(() => this.glossary.find(this.term()));
  protected readonly slug = computed(() => anchor(this.term()));
  /** The full name, when it differs from the term, as for an acronym. */
  protected readonly fullName = computed(() => {
    const entry = this.entry();
    return entry?.fullName && entry.fullName !== entry.term ? entry.fullName : null;
  });
  private readonly glossary = inject(GlossaryService);
  private readonly trigger = viewChild.required<ElementRef<HTMLButtonElement>>('trigger');
  private readonly panel = viewChild.required<ElementRef<HTMLElement>>('panel');

  /** Keyboard focus opens it; a pointer opens it by clicking. */
  protected focused(event: FocusEvent): void {
    const button = event.target as HTMLButtonElement;
    if (button.matches(':focus-visible') && !this.panel().nativeElement.matches(':popover-open')) {
      this.panel().nativeElement.showPopover();
    }
  }

  /** Below the term, kept inside the window. */
  protected placed(event: Event): void {
    if ((event as ToggleEvent).newState !== 'open') {
      return;
    }
    const box = this.trigger().nativeElement.getBoundingClientRect();
    const panel = this.panel().nativeElement;
    const left = Math.max(8, Math.min(box.left, window.innerWidth - panel.offsetWidth - 8));
    panel.style.top = `${String(box.bottom + 4)}px`;
    panel.style.left = `${String(left)}px`;
  }

  /** Focus that leaves the term and its popover closes the popover. */
  protected left(event: FocusEvent): void {
    const to = event.relatedTarget as Node | null;
    if (to && !this.panel().nativeElement.contains(to) && to !== this.trigger().nativeElement) {
      this.close();
    }
  }

  protected close(): void {
    this.panel().nativeElement.hidePopover();
  }
}
