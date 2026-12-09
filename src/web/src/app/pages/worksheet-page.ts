import { Component } from '@angular/core';

/** The worksheet, with search and results (WS-01..07, RES-01..06); built in the next steps of B7. */
@Component({
  selector: 'app-worksheet-page',
  styleUrl: './worksheet-page.scss',
  template: `
    <h1>Worksheet</h1>
    <p class="empty">Search for a code or a service to begin.</p>
  `,
})
export class WorksheetPage {}
