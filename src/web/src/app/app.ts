import { Component, computed, inject, viewChild } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { catchError, filter, map, of, switchMap, take } from 'rxjs';
import { type SetupDone, SetupWizard } from './admin/setup-wizard';
import { Api } from './api/api';
import { AccountService } from './core/account';
import { SetupLoad } from './core/setup-load';
import { Status } from './shared/status';
import { drawWhole } from './shell/draw';
import { HelpPanel } from './shell/help-panel';
import { typing } from './shell/shortcuts';
import { ThemeSwitch } from './shell/theme-switch';
import { ToTop } from './shell/to-top';

/** Every screen's header (name, the screens, theme, help) and footer (About, glossary, version). */
@Component({
  imports: [
    HelpPanel,
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
    SetupWizard,
    Status,
    ThemeSwitch,
    ToTop,
  ],
  selector: 'app-root',
  styleUrl: './app.scss',
  templateUrl: './app.html',
  host: { '(document:keydown)': 'key($event)' },
})
export class App {
  protected readonly draw = drawWhole();
  protected readonly account = inject(AccountService);
  protected readonly setupLoad = inject(SetupLoad);
  protected readonly checking = computed(() => this.account.state().kind === 'checking');
  private readonly router = inject(Router);
  /** The screens this account can open, in the header (ADM-10, BULK-01). */
  protected readonly sections = computed(() => [
    { path: '/', text: 'Worksheet' },
    ...(this.account.canUseJobs() ? [{ path: '/jobs', text: 'Bulk jobs' }] : []),
    { path: '/data', text: 'Medicare data' },
    ...(this.account.isAdmin() ? [{ path: '/admin', text: 'Administration' }] : []),
  ]);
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
   * the same under Needs attention, so the banner is left off Administration, whose menu then never moves.
   */
  protected readonly attention = computed(() => {
    const state = this.account.state();
    if (state.kind !== 'signedIn' || this.url().startsWith('/admin')) return null;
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

  protected openHelp(): void {
    this.help().open();
  }

  /** Setup done: the worksheet opens, with the load of the current year above it (ADM-10, ADR 0063). */
  protected setupFinished(done: SetupDone): void {
    this.account.check();
    void this.router.navigateByUrl('/');
    if (done.load) {
      void this.setupLoad.start(new Date().getFullYear(), done.before);
    }
  }

  protected key(event: KeyboardEvent): void {
    if (typing(event) || event.ctrlKey || event.metaKey || event.altKey) {
      return;
    }
    if (event.key === '?') {
      event.preventDefault();
      this.openHelp();
    }
  }
}
