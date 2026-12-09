import { Component, inject, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { RouterLink, RouterOutlet } from '@angular/router';
import { catchError, of } from 'rxjs';
import { Api } from './api/api';
import { HelpPanel } from './shell/help-panel';
import { typing } from './shell/shortcuts';
import { ThemeSwitch } from './shell/theme-switch';

/** Every screen's header (name, theme, help) and footer (About, version). */
@Component({
  imports: [HelpPanel, RouterLink, RouterOutlet, ThemeSwitch],
  selector: 'app-root',
  styleUrl: './app.scss',
  templateUrl: './app.html',
  host: { '(document:keydown)': 'key($event)' },
})
export class App {
  protected readonly about = toSignal(
    inject(Api)
      .about()
      .pipe(catchError(() => of(null))),
  );
  private readonly help = viewChild.required(HelpPanel);

  protected openHelp(): void {
    this.help().open();
  }

  protected key(event: KeyboardEvent): void {
    if (event.key === '?' && !typing(event) && !event.ctrlKey && !event.metaKey && !event.altKey) {
      event.preventDefault();
      this.openHelp();
    }
  }
}
