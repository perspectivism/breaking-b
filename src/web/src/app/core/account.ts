import { DOCUMENT, Injectable, computed, inject, signal } from '@angular/core';
import { toObservable } from '@angular/core/rxjs-interop';
import { filter, map, take, type Observable } from 'rxjs';
import { Api } from '../api/api';
import { Drafts, signedOutAt, signedOutKey } from '../worksheet/drafts';
import { SignIn } from './sign-in';

/**
 * When this tab signed in, in session storage: a tab that signed in before the last sign-out is signed out. In local
 * storage, the last sign-in of any tab.
 */
export const signedInKey = 'breakingb.signedIn';

/** When this tab last tried to sign in without asking, in session storage, so that it tries only once. */
export const triedKey = 'breakingb.signInTried';

export type AccountState =
  | { readonly kind: 'checking' }
  | {
      readonly kind: 'signedIn';
      readonly id: string;
      readonly roles: readonly string[];
      /** No one holds the Admin role (IAM-06). */
      readonly noAdmin: boolean;
      /** An Admin has finished first-run setup (ADM-10). */
      readonly setupComplete: boolean;
      /** For an Admin, held releases and open notices (ING-07, ING-14); 0 for anyone else. */
      readonly heldReleases: number;
      readonly openNotices: number;
      /** Licenses that could not be read during setup and can be accepted now (ADM-10). */
      readonly licensesToAccept: number;
      /** Which AI features the web app offers (AI-01, AI-04, AI-14). */
      readonly ai: { readonly enabled: boolean; readonly webLookup: boolean };
    }
  | { readonly kind: 'signedOut' }
  | { readonly kind: 'needsSignIn' }
  | { readonly kind: 'failed' };

/**
 * Who is signed in, and sign-out across tabs (WS-07, ADR 0023). Nothing is shown until this is known. With Entra
 * (IAM-01), sign-in and sign-out go to Microsoft's sign-in page and back, and a new tab goes there without being asked.
 * Development sign-in has no real sign-out: Sign out clears this browser's state and Sign in asks the server again.
 */
@Injectable({ providedIn: 'root' })
export class AccountService {
  private readonly api = inject(Api);
  private readonly drafts = inject(Drafts);
  private readonly signInService = inject(SignIn);
  /** When this page was opened or signed in on: a sign-out since then clears it. */
  private since = Date.now();
  readonly state = signal<AccountState>({ kind: 'checking' });
  /** Who took an action, in words: "you" for this account, otherwise "another person"; the audit log keeps the ID. */
  who(id: string): string {
    const state = this.state();
    return state.kind === 'signedIn' && state.id === id ? 'you' : 'another person';
  }

  readonly isAdmin = computed(() => {
    const state = this.state();
    return state.kind === 'signedIn' && state.roles.includes('Admin');
  });
  /**
   * Whether the account is an Admin, once that is known: a route asked for before then waits. It reads the signal
   * itself, not the value the observable replays, which is the last one before a check started.
   */
  readonly admin$: Observable<boolean> = toObservable(this.state).pipe(
    filter(() => this.state().kind !== 'checking'),
    take(1),
    map(() => this.isAdmin()),
  );
  /** A User or Admin account, which can run bulk jobs (BULK-01). */
  readonly canUseJobs = computed(() => {
    const state = this.state();
    return (
      state.kind === 'signedIn' && (state.roles.includes('User') || state.roles.includes('Admin'))
    );
  });
  /** Whether the account can run bulk jobs, once that is known, read as for admin$. */
  readonly jobs$: Observable<boolean> = toObservable(this.state).pipe(
    filter(() => this.state().kind !== 'checking'),
    take(1),
    map(() => this.canUseJobs()),
  );
  /** AI is on and Foundry is connected, so explanations and questions are offered (AI-01, AI-14). */
  readonly aiOn = computed(() => {
    const state = this.state();
    return state.kind === 'signedIn' && state.ai.enabled;
  });
  /** Web lookup and price references are offered (AI-04, PS-11). */
  readonly webLookupOn = computed(() => {
    const state = this.state();
    return state.kind === 'signedIn' && state.ai.webLookup;
  });
  /** Signed in, and the instance is set up, so its screens can be used. */
  readonly ready = computed(() => {
    const state = this.state();
    return state.kind === 'signedIn' && state.setupComplete;
  });

  constructor() {
    const view = inject(DOCUMENT).defaultView;
    // Another tab signed out: clear this one too.
    view?.addEventListener('storage', (event) => {
      if (event.key === signedOutKey && event.newValue) {
        this.signedOut();
      }
    });
    // Back to this tab: what needed an Admin may have been done in another one (ING-07).
    view?.document.addEventListener('visibilitychange', () => {
      if (view.document.visibilityState === 'visible' && this.isAdmin()) {
        this.refresh();
      }
    });
    // Shown again from the back/forward cache: check before showing anything.
    view?.addEventListener('pageshow', (event) => {
      if (!event.persisted) {
        return;
      }
      if (signedOutAt() > this.since) {
        this.signedOut();
      } else {
        this.check();
      }
    });
    this.check();
  }

  /**
   * Reads the account again behind what is shown, such as what needs an Admin once files have loaded or a note is
   * dismissed. When it cannot be read, what is shown stays.
   */
  refresh(): void {
    if (this.state().kind === 'signedIn') {
      this.ask(true);
    }
  }

  check(): void {
    if (signedOutAt() > 0 && this.signedInAt() < signedOutAt()) {
      this.signedOut();
      // Someone signed in again since, in another tab: this one starts afresh as whoever Microsoft knows now.
      if (this.signInService.entra && stored('local', signedInKey) > signedOutAt()) {
        this.signInSilently();
      }
      return;
    }
    this.state.set({ kind: 'checking' });
    if (!this.signInService.entra) {
      this.ask();
      return;
    }
    this.signInService.account().then(
      (account) => {
        if (this.state().kind !== 'checking') {
          return;
        }
        if (account) {
          this.ask();
        } else {
          this.signInSilently();
        }
      },
      () => {
        // Back from a silent try that Microsoft refused: the person signs in with the button.
        this.state.set({ kind: this.tried() ? 'needsSignIn' : 'failed' });
      },
    );
  }

  /** Signs this tab in without asking, once; the page with **Sign in** shows when that does not work. */
  private signInSilently(): void {
    if (this.tried()) {
      this.state.set({ kind: 'needsSignIn' });
      return;
    }
    this.state.set({ kind: 'checking' });
    this.since = Date.now();
    write(() => {
      sessionStorage.setItem(signedInKey, String(this.since));
      sessionStorage.setItem(triedKey, String(this.since));
    });
    // Without storage it could not tell that it had tried, and would go back and forth.
    if (!this.tried()) {
      this.state.set({ kind: 'needsSignIn' });
      return;
    }
    this.signInService.signIn(true).catch(() => {
      this.state.set({ kind: 'needsSignIn' });
    });
  }

  /** This tab tried to sign in without asking, and no tab has signed in since. */
  private tried(): boolean {
    const at = stored('session', triedKey);
    return at > 0 && at >= stored('local', signedInKey);
  }

  signIn(): void {
    this.since = Date.now();
    write(() => {
      this.signInStore().setItem(signedInKey, String(this.since));
      sessionStorage.removeItem(triedKey);
    });
    if (this.signInService.entra) {
      this.signInService.signIn().catch(() => {
        this.state.set({ kind: 'failed' });
      });
    } else {
      this.check();
    }
  }

  signOut(): void {
    write(() => {
      localStorage.setItem(signedOutKey, String(Date.now()));
    });
    this.signedOut(true);
    if (this.signInService.entra) {
      void this.signInService.signOut();
    }
  }

  private ask(behind = false): void {
    this.api.account().subscribe({
      next: (account) => {
        // Signed out meanwhile, here or in another tab: it stays so.
        if (this.state().kind !== (behind ? 'signedIn' : 'checking')) {
          return;
        }
        if (this.signInService.entra) {
          this.keepSignedIn();
        }
        this.state.set({
          kind: 'signedIn',
          id: account.id,
          roles: account.roles,
          noAdmin: account.noAdmin,
          setupComplete: account.setupComplete,
          heldReleases: Number(account.heldReleases),
          openNotices: Number(account.openNotices),
          licensesToAccept: Number(account.licensesToAccept),
          ai: { enabled: account.ai?.enabled ?? false, webLookup: account.ai?.webLookup ?? false },
        });
      },
      error: () => {
        if (!behind && this.state().kind === 'checking') {
          this.state.set({ kind: 'failed' });
        }
      },
    });
  }

  /** Tells tabs opened from now on that someone has signed in since the last sign-out. */
  private keepSignedIn(): void {
    write(() => {
      sessionStorage.removeItem(triedKey);
      if (this.signedInAt() > stored('local', signedInKey)) {
        localStorage.setItem(signedInKey, String(this.signedInAt()));
      }
    });
  }

  private signedOut(here = false): void {
    this.drafts.clear();
    write(() => {
      sessionStorage.removeItem(signedInKey);
    });
    // Signing out here clears this tab's tokens on the way to Microsoft.
    if (this.signInService.entra && !here) {
      this.signInService.forget();
    }
    this.state.set({ kind: 'signedOut' });
  }

  /** The last sign-in that counts for this tab, or 0. */
  private signedInAt(): number {
    return stored(this.signInService.entra ? 'session' : 'local', signedInKey);
  }

  /**
   * Development sign-in has one person, so signing in counts for every tab. With Entra each tab signs in for itself: another
   * may still hold the account of whoever signed out.
   */
  private signInStore(): Storage {
    return this.signInService.entra ? sessionStorage : localStorage;
  }
}

/** A time kept in this browser, or 0. */
function stored(where: 'local' | 'session', key: string): number {
  try {
    const store = where === 'local' ? localStorage : sessionStorage;
    return Number(store.getItem(key) ?? 0) || 0;
  } catch {
    return 0;
  }
}

function write(action: () => void): void {
  try {
    action();
  } catch {
    // Storage unavailable: the state lasts for this page.
  }
}
