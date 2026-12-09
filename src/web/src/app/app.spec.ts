import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { App } from './app';

describe('App', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
  });

  it('shows the product name, linked to the start page', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const link = (fixture.nativeElement as HTMLElement).querySelector('header a.brand');
    expect(link?.textContent).toBe('Breaking B');
    expect(link?.getAttribute('href')).toBe('/');
  });

  it('shows the version of this build in the footer (LIC-07)', async () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController).expectOne('/api/about').flush({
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
});
