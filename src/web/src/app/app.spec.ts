import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { App } from './app';

const account = (change: object = {}) => ({
  id: 'someone',
  roles: ['User'],
  noAdmin: false,
  setupComplete: true,
  ...change,
});

describe('App', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
  });

  async function signedIn(change: object = {}): Promise<HTMLElement> {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController).expectOne('/api/v1/account').flush(account(change));
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  it('shows the product name, linked to the start page', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const link = (fixture.nativeElement as HTMLElement).querySelector('header a.brand');
    expect(link?.textContent).toBe('Breaking B');
    expect(link?.getAttribute('href')).toBe('/');
  });

  it('shows the version of this build in the footer once signed in [LIC-07]', async () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectNone('/api/about');
    http.expectOne('/api/v1/account').flush(account());
    await fixture.whenStable();
    http.expectOne('/api/about').flush({
      version: '1.2.3',
      commit: null,
      dirty: true,
      localBuild: true,
      source: null,
      engineVersion: '1',
      license: 'AGPL-3.0-only',
    });
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('footer')?.textContent).toContain(
      'Version 1.2.3',
    );
  });

  it('asks everyone but an Admin to wait until setup is finished [ADM-10]', async () => {
    const page = await signedIn({ setupComplete: false });
    expect(page.querySelector('h1')?.textContent).toBe('Breaking B is being set up');
    expect(page.querySelector('app-code-search')).toBeNull();
  });

  it('warns everyone when no one holds the Admin role [IAM-06]', async () => {
    const page = await signedIn({ noAdmin: true });
    expect(page.querySelector('.banner')?.textContent).toContain('No one holds the Admin role');
  });

  it('tells an Admin on every page when releases are held or notices are open [ING-07] [ING-14]', async () => {
    const page = await signedIn({ roles: ['Admin'], heldReleases: 2, openNotices: 1 });
    const banner = page.querySelector('.banner');
    expect(banner?.textContent).toContain('2 releases are held and 1 notice is open.');
    expect(banner?.querySelector('a')?.getAttribute('href')).toBe('/admin/status');
  });

  it('shows no Admin banner when nothing waits', async () => {
    expect((await signedIn({ roles: ['Admin'] })).querySelector('.banner')).toBeNull();
  });

  it('links Administration for an Admin only [ADM-01]', async () => {
    expect((await signedIn()).querySelector('nav[aria-label="Main"] a[href="/admin"]')).toBeNull();
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    expect(
      (await signedIn({ roles: ['Admin'] })).querySelector(
        'nav[aria-label="Main"] a[href="/admin"]',
      ),
    ).not.toBeNull();
  });
});
