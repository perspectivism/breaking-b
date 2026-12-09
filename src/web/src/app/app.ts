import { Component, computed, inject, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { Router, RouterLink, RouterOutlet } from '@angular/router';
import { catchError, of } from 'rxjs';
import { Api, type Schemas } from './api/api';
import { AccountService } from './core/account';
import { HelpPanel } from './shell/help-panel';
import { typing } from './shell/shortcuts';
import { ThemeSwitch } from './shell/theme-switch';
import { CodeSearch } from './worksheet/code-search';
import { WorksheetStore } from './worksheet/worksheet-store';

/** Every screen's header (name, theme, help) and footer (About, version). */
@Component({
  imports: [CodeSearch, HelpPanel, RouterLink, RouterOutlet, ThemeSwitch],
  selector: 'app-root',
  styleUrl: './app.scss',
  templateUrl: './app.html',
  host: { '(document:keydown)': 'key($event)' },
})
export class App {
  protected readonly account = inject(AccountService);
  protected readonly worksheet = inject(WorksheetStore);
  protected readonly checking = computed(() => this.account.state().kind === 'checking');
  private readonly router = inject(Router);
  private readonly search = viewChild(CodeSearch);
  protected readonly about = toSignal(
    inject(Api)
      .about()
      .pipe(catchError(() => of(null))),
  );
  private readonly help = viewChild.required(HelpPanel);

  protected openHelp(): void {
    this.help().open();
  }

  /** A code chosen in search goes into the worksheet, from any screen (SRCH-01). */
  protected chosen(item: Schemas['SearchItem']): void {
    this.worksheet.addFromSearch(item);
    if (this.router.url !== '/') {
      void this.router.navigateByUrl('/');
    }
  }

  /** Load data for the date, chosen in search: the worksheet says how the load goes (SRCH-02). */
  protected loadData(releaseIds: readonly string[]): void {
    void this.worksheet.loadData(releaseIds);
    if (this.router.url !== '/') {
      void this.router.navigateByUrl('/');
    }
  }

  protected key(event: KeyboardEvent): void {
    if (typing(event) || event.ctrlKey || event.metaKey || event.altKey) {
      return;
    }
    if (event.key === '?') {
      event.preventDefault();
      this.openHelp();
    } else if (event.key === '/' && this.search()) {
      event.preventDefault();
      this.search()?.focus();
    }
  }
}
