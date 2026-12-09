import { Component, ElementRef, viewChild } from '@angular/core';
import { Status } from '../shared/status';

/** Keyboard shortcuts and the status legend (DSN-03, DSN-06). */
@Component({
  selector: 'app-help-panel',
  imports: [Status],
  styleUrl: './help-panel.scss',
  template: `
    <dialog #dialog aria-labelledby="help-title" closedby="any">
      <header>
        <h2 id="help-title">Help</h2>
        <button type="button" (click)="close()">Close</button>
      </header>
      <h3>Keyboard shortcuts</h3>
      <table>
        <caption class="visually-hidden">
          Keyboard shortcuts
        </caption>
        <tbody>
          <tr>
            <th scope="row"><kbd>/</kbd></th>
            <td>Search</td>
          </tr>
          <tr>
            <th scope="row"><kbd>Ctrl</kbd> or <kbd>Cmd</kbd> + <kbd>Enter</kbd></th>
            <td>Price or Reprice</td>
          </tr>
          <tr>
            <th scope="row"><kbd>?</kbd></th>
            <td>This help</td>
          </tr>
        </tbody>
      </table>
      <h3>Statuses</h3>
      <ul class="legend">
        <li><app-status kind="neutral">Priced, Checked</app-status></li>
        <li><app-status kind="info">Provisional estimate, Default used</app-status></li>
        <li>
          <app-status kind="caution">Before edits, Needs review, Partially checked</app-status>
        </li>
        <li>
          <app-status kind="critical">Not covered, Invalid, Above limiting charge</app-status>
        </li>
        <li><app-status kind="muted">Unavailable, Skipped, Not compared</app-status></li>
      </ul>
    </dialog>
  `,
})
export class HelpPanel {
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  open(): void {
    this.dialog().nativeElement.showModal();
  }

  close(): void {
    this.dialog().nativeElement.close();
  }
}
