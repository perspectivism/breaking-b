import { Component } from '@angular/core';

/**
 * The two stars that mark what AI does: an offer, its dialog and the card shown while it works. They stand still unless
 * the place that shows them sets `--twinkles`, how often they twinkle (DSN-07).
 */
@Component({
  selector: 'app-sparkles',
  styleUrl: './sparkles.scss',
  template: `
    <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
      <path d="M10 3l1.8 5.2L17 10l-5.2 1.8L10 17l-1.8-5.2L3 10l5.2-1.8z" />
      <path d="M18.5 14l.9 2.6 2.6.9-2.6.9-.9 2.6-.9-2.6-2.6-.9 2.6-.9z" />
    </svg>
  `,
})
export class Sparkles {}
