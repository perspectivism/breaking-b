import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { App } from './app';
import { SetupLoad } from './core/setup-load';

const account = (change: object = {}) => ({
  id: 'someone',
  roles: ['User'],
  noAdmin: false,
  setupComplete: true,
  heldReleases: 0,
  openNotices: 0,
  licensesToAccept: 0,
  ...change,
});

describe('App', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
  });

  async function signedIn(change: object = {}): Promise<HTMLElement> {
    await TestBed.inject(Router).navigateByUrl('/');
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
    const banners = [...page.querySelectorAll('.banner')];
    expect(banners.map((b) => b.querySelector('app-status')?.textContent.trim())).toEqual([
      '2 of Medicare’s files are on hold.',
      '1 notice needs a look.',
    ]);
    expect(banners.map((b) => b.querySelector('a')?.getAttribute('href'))).toEqual([
      '/admin/releases',
      '/admin/status',
    ]);
  });

  it('shows only how far the load is while files load after setup, then what is left [ADM-10]', async () => {
    localStorage.setItem('breaking-b.setup-load', '1');
    await TestBed.inject(Router).navigateByUrl('/');
    const progress = {
      files: 3,
      done: 2,
      total: 5,
      current: 'ZIP codes',
      checking: true,
      systems: [],
      earlierYears: [],
      percent: 30,
      minutesLeft: 4,
      saving: false,
    };
    const fixture = TestBed.createComponent(App);
    const page = fixture.nativeElement as HTMLElement;
    const http = TestBed.inject(HttpTestingController);
    fixture.detectChanges();
    http.expectOne('/api/v1/account').flush(account({ roles: ['Admin'], heldReleases: 70 }));
    await fixture.whenStable();
    http.expectOne('/api/v1/admin/setup/progress').flush(progress);
    await fixture.whenStable();
    expect(page.querySelectorAll('.banner')).toHaveLength(1);
    expect(page.querySelector('.banner')?.textContent).not.toContain('70');
    TestBed.inject(SetupLoad).dismiss();
    await fixture.whenStable();
    expect(page.querySelector('.banner')?.textContent).toContain('70 of Medicare’s files');
    expect(localStorage.getItem('breaking-b.setup-load')).toBeNull();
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
