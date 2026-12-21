import { Component, computed, inject, signal, viewChild } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { catchError, filter, map, of, switchMap, take } from 'rxjs';
import { SetupWizard } from './admin/setup-wizard';
import { Api, type Schemas } from './api/api';
import { AccountService } from './core/account';
import { PhraseLookup } from './lookup/phrase-lookup';
import { today } from './worksheet/model';
import { Status } from './shared/status';
import { HelpPanel } from './shell/help-panel';
import { typing } from './shell/shortcuts';
import { ThemeSwitch } from './shell/theme-switch';
import { CodeSearch } from './worksheet/code-search';
import { WorksheetStore } from './worksheet/worksheet-store';

/** Every screen's header (name, theme, help) and footer (About, version). */
@Component({
  imports: [
    CodeSearch,
    HelpPanel,
    PhraseLookup,
    RouterLink,
    RouterOutlet,
    SetupWizard,
    Status,
    ThemeSwitch,
  ],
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
  protected readonly search = viewChild(CodeSearch);
  protected readonly noAdmin = computed(() => {
    const state = this.account.state();
    return state.kind === 'signedIn' && state.noAdmin;
  });
  private readonly url = toSignal(
    this.router.events.pipe(
      filter((e) => e instanceof NavigationEnd),
      map((e) => e.urlAfterRedirects),
    ),
    { initialValue: this.router.url },
  );
  /**
   * What an Admin should look at, as one sentence, or null when nothing waits (ING-07, ING-14). The Status page lists
   * the same under Needs attention, so the banner is left off there.
   */
  protected readonly attention = computed(() => {
    const state = this.account.state();
    if (state.kind !== 'signedIn' || this.url().startsWith('/admin/status')) return null;
    const parts = [
      state.heldReleases === 1
        ? '1 release is held'
        : state.heldReleases > 1
          ? `${String(state.heldReleases)} releases are held`
          : '',
      state.openNotices === 1
        ? '1 notice is open'
        : state.openNotices > 1
          ? `${String(state.openNotices)} notices are open`
          : '',
    ].filter((p) => p !== '');
    return parts.length === 0 ? null : `${parts.join(' and ')}.`;
  });
  private readonly api = inject(Api);
  // About needs sign-in, so it is asked once someone is signed in.
  protected readonly about = toSignal(
    toObservable(this.account.state).pipe(
      filter((state) => state.kind === 'signedIn'),
      take(1),
      switchMap(() => this.api.about().pipe(catchError(() => of(null)))),
    ),
  );
  private readonly help = viewChild.required(HelpPanel);
  private readonly path = computed(() => this.url().split(/[?#]/)[0]);
  /** The worksheet, where Ctrl or Cmd+Enter prices (DSN-03). */
  protected readonly onWorksheet = computed(() => this.account.ready() && this.path() === '/');
  /** About, the one page that opens while setup is unfinished (LIC-07). */
  protected readonly onAbout = computed(() => this.path() === '/about');
  /** Signed in, with first-run setup not finished (ADM-10). */
  protected readonly inSetup = computed(
    () => this.account.state().kind === 'signedIn' && !this.account.ready(),
  );
  /** Search with Foundry, once chosen: its dialog is loaded only then (AI-04). */
  protected readonly lookupStart = signal<{
    readonly phrase: string;
    readonly date: string;
    readonly items: readonly Schemas['SearchItem'][];
  } | null>(null);

  protected openHelp(): void {
    this.help().open();
  }

  /** Setup done: the Licenses page is next, to accept the licenses that let in more codes and load data (ADM-10). */
  protected setupFinished(): void {
    this.account.check();
    void this.router.navigateByUrl('/admin/licenses');
  }

  /** A code chosen in search goes into the worksheet, from any screen (SRCH-01). */
  protected chosen(item: Schemas['SearchItem']): void {
    this.worksheet.addFromSearch(item);
    if (this.router.url !== '/') {
      void this.router.navigateByUrl('/');
    }
  }

  /** Search with Foundry, chosen in search: the phrase, editable, then the preview (AI-04). */
  protected lookUp(phrase: string, items: readonly Schemas['SearchItem'][]): void {
    // A date from an upload is never sent to web search, so the lookup then asks for today (BULK-08).
    const date = this.worksheet.searchDateMarked() ? today() : this.worksheet.searchDate();
    this.lookupStart.set({ phrase, date, items });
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
