import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { Status } from '../shared/status';
import { PriceSteps } from './price-steps';

/** How to price on the worksheet, the keyboard shortcuts that work on the current screen, and the status legend
 *  where results show (DSN-03, DSN-06). */
@Component({
  selector: 'app-help-panel',
  imports: [PriceSteps, Status],
  styleUrl: './help-panel.scss',
  template: `
    <dialog #dialog aria-labelledby="help-title" closedby="any" (close)="opened.set(false)">
      <!-- Built when it is opened, not with every page (DSN-04). -->
      @if (opened()) {
        <header>
          <h2 id="help-title">Help</h2>
          <button type="button" (click)="close()">Close</button>
        </header>
        @if (setup()) {
          <p>
            Nothing is saved until you choose Finish setup. You can change each choice later in
            Administration.
          </p>
        }
        @if (worksheet()) {
          <h3>How to price</h3>
          <app-price-steps />
        }
        <h3>Keyboard shortcuts</h3>
        <table>
          <caption class="visually-hidden">
            Keyboard shortcuts
          </caption>
          <tbody>
            @if (search()) {
              <tr>
                <th scope="row"><kbd>/</kbd></th>
                <td>Search</td>
              </tr>
            }
            @if (worksheet()) {
              <tr>
                <th scope="row"><kbd>Ctrl</kbd> or <kbd>Cmd</kbd> + <kbd>Enter</kbd></th>
                <td>Price claim or Reprice claim</td>
              </tr>
              <tr>
                <th scope="row"><kbd>Ctrl</kbd> or <kbd>Cmd</kbd> + <kbd>Z</kbd></th>
                <td>Undo New claim, while its Undo shows, outside a text field</td>
              </tr>
            }
            <tr>
              <th scope="row"><kbd>?</kbd></th>
              <td>This help</td>
            </tr>
          </tbody>
        </table>
        @if (search()) {
          <h3>Statuses</h3>
          <ul class="legend">
            <li><app-status kind="neutral">Priced, Checked</app-status></li>
            <li><app-status kind="info">Priced with earlier rates, Default used</app-status></li>
            <li>
              <app-status kind="caution">Before edits, Needs review, Partially checked</app-status>
            </li>
            <li>
              <app-status kind="critical">Not covered, Invalid, Above limiting charge</app-status>
            </li>
            <li><app-status kind="muted">Unavailable, Skipped, Not compared</app-status></li>
          </ul>
        }
      }
    </dialog>
  `,
})
export class HelpPanel {
  /** The search box shows, so / focuses it; results can show, so the legend applies. */
  readonly search = input(false);
  /** The worksheet is open, so Ctrl or Cmd+Enter prices it. */
  readonly worksheet = input(false);
  /** First-run setup is open. */
  readonly setup = input(false);

  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  protected readonly opened = signal(false);
  private readonly injector = inject(Injector);

  open(): void {
    this.opened.set(true);
    // Once its content is there, so focus lands on Close.
    afterNextRender(
      () => {
        if (!this.dialog().nativeElement.open) {
          this.dialog().nativeElement.showModal();
        }
      },
      { injector: this.injector },
    );
  }

  close(): void {
    this.dialog().nativeElement.close();
  }
}
