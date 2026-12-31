import type { HttpInterceptorFn } from '@angular/common/http';
import { DOCUMENT, Injectable, inject } from '@angular/core';
import type { AccountInfo, IPublicClientApplication } from '@azure/msal-browser';
import { from, switchMap } from 'rxjs';

/** How this instance signs people in, as the server writes it into the page (IAM-01). */
export interface SignInSettings {
  readonly mode: 'development' | 'entra';
  readonly authority?: string;
  readonly clientId?: string;
  readonly scope?: string;
}

/** The settings in the page's meta element; development sign-in when there are none. */
export function readSignIn(document: Document): SignInSettings {
  const content = document.querySelector('meta[name="breakingb-sign-in"]')?.getAttribute('content');
  try {
    const parsed = content ? (JSON.parse(content) as Partial<SignInSettings>) : null;
    if (parsed?.mode === 'entra' && parsed.authority && parsed.clientId && parsed.scope) {
      return {
        mode: 'entra',
        authority: parsed.authority,
        clientId: parsed.clientId,
        scope: parsed.scope,
      };
    }
  } catch {
    // Unreadable: development sign-in, which a deployment refuses, so nothing is signed in.
  }
  return { mode: 'development' };
}

/**
 * Entra sign-in for the web app (IAM-01, ADR 0011) through the Microsoft Authentication Library (MSAL), loaded only
 * when the instance uses Entra. Sign-in and sign-out redirect; tokens are kept for the tab's session and renewed
 * silently, and a token that needs the person again sends them to sign in.
 */
@Injectable({ providedIn: 'root' })
export class SignIn {
  readonly settings = readSignIn(inject(DOCUMENT));
  private client: Promise<IPublicClientApplication> | null = null;
  private forgetting: Promise<void> = Promise.resolve();
  /** Signed out here or in another tab: signing in again loads the page anew. */
  private left = false;

  get entra(): boolean {
    return this.settings.mode === 'entra';
  }

  /** The signed-in account after any redirect back from sign-in, or null. */
  async account(): Promise<AccountInfo | null> {
    const client = await this.msal();
    const result = await client.handleRedirectPromise();
    const account =
      result?.account ?? client.getActiveAccount() ?? client.getAllAccounts().at(0) ?? null;
    client.setActiveAccount(account);
    return account;
  }

  /**
   * Goes to Microsoft to sign in. Silently, Microsoft shows nothing: it signs in the one person it already knows in this
   * browser, or comes back without an account, such as when it needs a password.
   */
  async signIn(silently = false): Promise<void> {
    const client = await this.msal();
    await this.forgetting;
    await client.loginRedirect({ scopes: [this.scope], ...(silently && { prompt: 'none' }) });
  }

  /** Drops the tokens this tab keeps, after a sign-out in another tab. */
  forget(): void {
    this.left = true;
    this.forgetting = this.msal()
      .then((client) => client.clearCache())
      .catch(() => undefined);
  }

  async signOut(): Promise<void> {
    this.left = true;
    const client = await this.msal();
    await client.logoutRedirect({ account: client.getActiveAccount() });
  }

  /**
   * An access token for the API, or never, while the browser goes to sign in and after a sign-out: a request still
   * under way then must not send the browser to sign in.
   */
  async token(): Promise<string> {
    const client = await this.msal();
    const { InteractionRequiredAuthError } = await import('@azure/msal-browser');
    const account = client.getActiveAccount();
    if (account && !this.hasLeft()) {
      try {
        return (await client.acquireTokenSilent({ scopes: [this.scope], account })).accessToken;
      } catch (error) {
        if (!(error instanceof InteractionRequiredAuthError) && !this.hasLeft()) {
          throw error;
        }
      }
    }
    if (!this.hasLeft()) {
      await client.acquireTokenRedirect({ scopes: [this.scope] });
    }
    return new Promise<string>(() => undefined);
  }

  /** Asked again after each wait, since a sign-out may come in between. */
  private hasLeft(): boolean {
    return this.left;
  }

  private get scope(): string {
    return this.settings.scope ?? '';
  }

  protected msal(): Promise<IPublicClientApplication> {
    this.client ??= import('@azure/msal-browser').then(
      ({ createStandardPublicClientApplication }) =>
        createStandardPublicClientApplication({
          auth: {
            clientId: this.settings.clientId ?? '',
            authority: this.settings.authority,
            redirectUri: `${location.origin}/`,
            postLogoutRedirectUri: `${location.origin}/`,
          },
          cache: { cacheLocation: 'sessionStorage' },
        }),
    );
    return this.client;
  }
}

/** What needs the token: the API, and its description, which only a signed-in caller can read with Entra. */
const signed = ['/api/', '/openapi/'];

/** Sends the Entra access token with every API call. */
export const bearer: HttpInterceptorFn = (request, next) => {
  const signIn = inject(SignIn);
  if (!signIn.entra || !signed.some((path) => request.url.startsWith(path))) {
    return next(request);
  }
  return from(signIn.token()).pipe(
    switchMap((token) => next(request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }))),
  );
};
