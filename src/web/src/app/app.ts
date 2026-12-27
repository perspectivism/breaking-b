import { Component, computed, effect, inject, untracked, viewChild } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { catchError, filter, map, of, switchMap, take } from 'rxjs';
import { type SetupDone, SetupWizard } from './admin/setup-wizard';
import { Api } from './api/api';
import { AccountService } from './core/account';
import { DataWatch } from './core/data-watch';
import { Leaving } from './core/leaving';
import { SetupLoad, stillLoading } from './core/setup-load';
import { LoadBar } from './shared/load-bar';
import { Status } from './shared/status';
import { drawWhole } from './shell/draw';
import { focusLater } from './shared/focus-later';
import { HelpPanel } from './shell/help-panel';
import { typing } from './shell/shortcuts';
import { ThemeSwitch } from './shell/theme-switch';
import { ToTop } from './shell/to-top';

const sectionsKey = 'breaking-b.sections';

function remember(sections: readonly string[]): void {
  try {
    localStorage.setItem(sectionsKey, JSON.stringify(sections));
  } catch {
    // Without storage the next visit keeps room for every screen.
  }
}

function remembered(): readonly string[] {
  // Before the first sign-in here, those everyone has.
  const most = ['Worksheet', 'Bulk jobs', 'Medicare data', 'AI assistants'];
  try {
    const kept: unknown = JSON.parse(localStorage.getItem(sectionsKey) ?? 'null');
    return Array.isArray(kept) ? kept.filter((s) => typeof s === 'string') : most;
  } catch {
    return most;
  }
}

/** Every screen's header (name, the screens, theme, help) and footer (About, glossary, version). */
@Component({
  imports: [
    HelpPanel,
    LoadBar,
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
  host: {
    '(document:keydown)': 'key($event)',
    '(window:dragover)': 'missed($event)',
    '(window:drop)': 'missed($event)',
  },
})
export class App {
  protected readonly stillLoading = stillLoading;
  protected readonly draw = drawWhole();
  protected readonly account = inject(AccountService);
  protected readonly setupLoad = inject(SetupLoad);
  private readonly leaving = inject(Leaving);
  protected readonly checking = computed(() => this.account.state().kind === 'checking');
  private readonly router = inject(Router);
  private dragging?: ReturnType<typeof setTimeout>;

  /**
   * A file let go beside the box that takes it does nothing: the browser would open it in place of the page, and lose what
   * was entered there (WS-07). A file field takes a drop itself.
   */
  protected missed(event: DragEvent): void {
    const files = event.dataTransfer?.types.includes('Files') ? event.dataTransfer : null;
    const field = event.target instanceof Element && event.target.closest('input[type="file"]');
    // The boxes that take files light up while some are dragged over the page: the browser says so several times a second,
    // and nothing once they leave it.
    if (files) {
      clearTimeout(this.dragging);
      document.body.classList.toggle('dragging-files', event.type === 'dragover');
      this.dragging = setTimeout(() => {
        document.body.classList.remove('dragging-files');
      }, 500);
    }
    if (files && !event.defaultPrevented && !field) {
      event.preventDefault();
      files.dropEffect = 'none';
    }
  }

  /** The screens this account can open, in the header (ADM-10, BULK-01). */
  protected readonly sections = computed(() => [
    { path: '/', text: 'Worksheet' },
    ...(this.account.canUseJobs() ? [{ path: '/jobs', text: 'Bulk jobs' }] : []),
    { path: '/data', text: 'Medicare data' },
    { path: '/connect-ai', text: 'AI assistants' },
    ...(this.account.isAdmin() ? [{ path: '/admin', text: 'Administration' }] : []),
  ]);
  /** The screens' names as they were last time, or those everyone has: their row keeps its place until sign-in says which. */
  protected readonly expected = remembered();
  protected readonly noAdmin = computed(() => {
    const state = this.account.state();
    return state.kind === 'signedIn' && state.noAdmin;
  });
  private readonly url = toSignal(
    this.router.events.pipe(
      filter((e) => e instanceof NavigationEnd),
      map((e) => e.urlAfterRedirects),
    ),
    // Until the first page is known, nothing is drawn for it: a banner would come and go (DSN-04).
    { initialValue: this.router.navigated ? this.router.url : '' },
  );
  /**
   * What needs an Admin, each with the page to go to (ING-07, ING-14); none while Medicare's files still load, which the
   * bar says. The Status page lists the same, so the banner is left off Administration, whose menu then never moves.
   */
  protected readonly attention = computed(() => {
    const state = this.account.state();
    if (
      state.kind !== 'signedIn' ||
      this.url() === '' ||
      this.url().startsWith('/admin') ||
      this.setupLoad.state()?.running === true
    ) {
      return [];
    }
    const { heldReleases: held, openNotices: notices, licensesToAccept: licenses } = state;
    return [
      ...(licenses > 0
        ? [
            {
              text: `${String(licenses)} ${licenses === 1 ? 'license is' : 'licenses are'} ready to accept. The website could not be reached during setup.`,
              link: licenses === 1 ? 'Read and accept it' : 'Read and accept them',
              path: '/admin/licenses',
            },
          ]
        : []),
      ...(held > 0
        ? [
            {
              text: `${String(held)} of Medicare’s files ${held === 1 ? 'is' : 'are'} on hold.`,
              link: 'See why, and what to do',
              path: '/admin/releases',
            },
          ]
        : []),
      ...(notices > 0
        ? [
            {
              text: `${String(notices)} ${notices === 1 ? 'notice needs' : 'notices need'} a look.`,
              link: notices === 1 ? 'Read it' : 'Read them',
              path: '/admin/status',
            },
          ]
        : []),
    ];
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

  private readonly watch = inject(DataWatch);

  constructor() {
    // What needs an Admin is done on Administration's pages, partly by ingestion after they are left: counted again on
    // the way out, so no other page asks for what is done (ING-07).
    let before = '';
    this.router.events
      .pipe(
        filter((e) => e instanceof NavigationEnd),
        takeUntilDestroyed(),
      )
      .subscribe((e) => {
        if (before.startsWith('/admin') && !e.urlAfterRedirects.startsWith('/admin')) {
          this.account.refresh();
        }
        before = e.urlAfterRedirects;
      });
    effect(() => {
      const { kind } = this.account.state();
      if (kind === 'signedIn') {
        remember(this.account.ready() ? this.sections().map((s) => s.text) : []);
      }
    });
    effect(() => {
      if (this.account.ready()) {
        untracked(() => {
          this.watch.start();
        });
      }
    });
    effect(() => {
      if (this.account.ready() && this.account.isAdmin()) {
        untracked(() => {
          this.setupLoad.resume();
        });
      }
    });
  }

  /** After a button that goes away with what it closed: a keyboard goes on from the page, not from the top of the window. */
  protected focusMain(): void {
    focusLater('main');
  }

  /** Typed changes the open page holds are asked about first, as on any other way out (DSN-09). */
  protected async signOut(): Promise<void> {
    if (await this.leaving.may()) {
      this.account.signOut();
    }
  }

  protected openHelp(): void {
    this.help().open();
  }

  /** Setup done: the worksheet opens, with the load of Medicare's files above it (ADM-10, ADR 0063). */
  protected setupFinished(done: SetupDone): void {
    this.account.check();
    void this.router.navigateByUrl('/').then(() => {
      // The setup page is long, and its button far down it: the claim opens at its top, header and all.
      window.scrollTo({ top: 0, behavior: 'instant' });
      this.focusMain();
    });
    if (done.load) {
      this.setupLoad.start(done.before);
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
