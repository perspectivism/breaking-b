import { TestBed } from '@angular/core/testing';
import type { IPublicClientApplication } from '@azure/msal-browser';
import { SignIn, readSignIn } from './sign-in';

/** Counts the times the browser would go to Microsoft for a token. */
class WatchedSignIn extends SignIn {
  redirects = 0;

  protected override msal(): Promise<IPublicClientApplication> {
    return Promise.resolve({
      getActiveAccount: () => null,
      acquireTokenRedirect: () => {
        this.redirects++;
        return Promise.resolve();
      },
      logoutRedirect: () => Promise.resolve(),
      clearCache: () => Promise.resolve(),
    } as unknown as IPublicClientApplication);
  }
}

describe('SignIn', () => {
  it('sends the browser to sign in for a token, and never after a sign-out here or in another tab [IAM-01]', async () => {
    const settled = () => new Promise((resolve) => setTimeout(resolve, 50));
    for (const [leave, redirects] of [
      [() => undefined, 1],
      [(s: SignIn) => void s.signOut(), 0],
      [
        (s: SignIn) => {
          s.forget();
        },
        0,
      ],
    ] as const) {
      const signIn = TestBed.runInInjectionContext(() => new WatchedSignIn());
      leave(signIn);
      void signIn.token();
      // A redirect that is to come is waited for; that none comes shows only after a while.
      await (redirects > 0
        ? vi.waitFor(() => {
            expect(signIn.redirects).toBe(redirects);
          })
        : settled());
      expect(signIn.redirects).toBe(redirects);
    }
  });
});

function page(content: string | null): Document {
  const document = new DOMParser().parseFromString(
    '<html><head></head><body></body></html>',
    'text/html',
  );
  if (content !== null) {
    const meta = document.createElement('meta');
    meta.name = 'breakingb-sign-in';
    meta.content = content;
    document.head.append(meta);
  }
  return document;
}

describe('readSignIn', () => {
  it('reads Entra sign-in from the page [IAM-01]', () => {
    const entra = {
      mode: 'entra',
      authority: 'https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000',
      clientId: '00000000-0000-0000-0000-000000000001',
      scope: 'api://00000000-0000-0000-0000-000000000001/app.access',
    };
    expect(readSignIn(page(JSON.stringify(entra)))).toEqual(entra);
  });

  it('falls back to development sign-in without settings, or with incomplete or unreadable ones', () => {
    expect(readSignIn(page(null))).toEqual({ mode: 'development' });
    expect(readSignIn(page('{"mode":"entra"}'))).toEqual({ mode: 'development' });
    expect(readSignIn(page('not json'))).toEqual({ mode: 'development' });
  });
});
