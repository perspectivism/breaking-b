import { Component, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { Schemas } from '../api/api';
import { Loads, loadFailure, loadOutcome } from '../core/loads';
import { Status } from '../shared/status';
import { when } from '../shared/when';
import { AdminApi, refusal } from './admin-api';
import { channelNames } from './cpt-parts';

type License = Schemas['LicenseItem'];
type Channels = Schemas['CptChannels'];

/**
 * The license checklist (CPT-04, CPT-11, CPT-12, ADR 0047): every license this instance can accept, each with its text
 * and its statements, none ticked; where CPT content is served; and one button that accepts every license whose
 * statements are all ticked, saves the channels and loads the year. Breaking B never accepts on anyone's behalf.
 */
@Component({
  selector: 'app-licenses-page',
  imports: [Status],
  styleUrl: './admin.scss',
  template: `
    <h1>Licenses</h1>
    <p>
      Some codes in Medicare's files belong to others: CPT codes to the American Medical
      Association, dental codes to the American Dental Association, provider taxonomy codes to the
      National Uniform Claim Committee. Breaking B loads and uses them only under a license you
      accept here. Tick every statement of each license you hold, then accept them together.
    </p>
    <p role="status" class="hint">{{ notice() }}</p>
    @if (failed()) {
      <p role="alert">
        <app-status kind="critical">The licenses could not be read.</app-status>
        <button type="button" (click)="read()">Try again</button>
      </p>
    } @else if (licenses().length === 0) {
      <p class="hint">Reading…</p>
    } @else {
      @for (l of licenses(); track l.id) {
        <section class="card" [attr.aria-labelledby]="'license-' + l.id">
          <h2 [id]="'license-' + l.id">{{ l.name }}</h2>
          <p>
            @if (l.holds && l.held; as h) {
              <app-status kind="neutral"
                >Accepted by {{ h.acceptedBy }} on {{ when(h.acceptedAt) }}</app-status
              >
            } @else if (l.withdrawn) {
              <app-status kind="caution">{{ l.withdrawn }}</app-status>
            } @else if (l.waiting) {
              <app-status kind="muted">{{ l.waiting }}</app-status>
            } @else {
              <app-status kind="muted">Not accepted</app-status>
            }
          </p>
          <p>Covers: {{ l.covers }}. Licensor: {{ l.holder }}.</p>
          @if (l.requires; as needed) {
            <p class="hint">Also needs the {{ nameOf(needed) }} license.</p>
          }
          @if (l.text) {
            @if (l.sourceUrl) {
              <p class="hint">
                From <span class="mono">{{ l.sourceUrl }}</span>.
              </p>
            }
            <pre tabindex="0" [attr.aria-label]="l.name + ': license text'">{{ l.text }}</pre>
          }
          @if (l.holds) {
            <button type="button" [disabled]="busy()" (click)="withdraw(l)">
              Withdraw {{ l.name }}
            </button>
          } @else if (!l.waiting && l.text) {
            <fieldset>
              <legend>Confirm each statement to accept</legend>
              @for (statement of l.statements; track $index) {
                <div class="check">
                  <input
                    type="checkbox"
                    [id]="'statement-' + l.id + '-' + $index"
                    [disabled]="busy()"
                    [checked]="ticked()[l.id]?.[$index] === true"
                    (change)="tick(l, $index, $any($event.target).checked)"
                  />
                  <label [for]="'statement-' + l.id + '-' + $index">{{ statement }}</label>
                </div>
              }
            </fieldset>
          }
          @if (l.id === 'ama') {
            <fieldset>
              <legend>Serve CPT codes and descriptions in</legend>
              @for (c of channelNames; track c.key) {
                <div class="check">
                  <input
                    type="checkbox"
                    [id]="'serve-' + c.key"
                    [disabled]="busy()"
                    [checked]="serve()[c.key] === true"
                    (change)="setChannel(c.key, $any($event.target).checked)"
                  />
                  <label [for]="'serve-' + c.key">{{ c.text }}</label>
                </div>
              }
            </fieldset>
            <p class="hint">
              AI use of CPT content, uploads and removal are on the CPT content page.
            </p>
          }
        </section>
      }

      <h2>Accept and load</h2>
      <p class="hint">
        @if (chosen().length > 0) {
          Accepts {{ chosenNames() }}, saves where CPT content is served, then loads all of
          {{ year }}. Files already loaded are loaded again with what the licenses add, within about
          a minute.
        } @else {
          Tick every statement of at least one license, or change where CPT content is served.
        }
      </p>
      @if (missing(); as m) {
        <p role="alert">
          <app-status kind="caution">{{ m }}</app-status>
        </p>
      }
      <button
        type="button"
        class="primary"
        [disabled]="busy() || (chosen().length === 0 && !channelsChanged()) || missing() !== null"
        (click)="acceptAndLoad()"
      >
        Accept selected and load data
      </button>
      <div class="loading" [attr.aria-busy]="busy()">
        @if (busy()) {
          <!-- Without a value, the bar shows work under way whose length is not known yet. -->
          @if (progress(); as p) {
            <progress [value]="p.done" [max]="p.total" aria-label="Releases loaded"></progress>
          } @else {
            <progress aria-label="Accepting"></progress>
          }
        }
        <p role="status" class="hint">{{ loadNotice() }}</p>
      </div>
    }
  `,
})
export class LicensesPage {
  protected readonly when = when;
  protected readonly channelNames = channelNames;
  protected readonly year = new Date().getFullYear();
  private readonly api = inject(AdminApi);
  private readonly loads = inject(Loads);
  protected readonly licenses = signal<readonly License[]>([]);
  protected readonly ticked = signal<Readonly<Partial<Record<string, readonly boolean[]>>>>({});
  private readonly channels = signal<Channels>({});
  protected readonly serve = signal<Channels>({});
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly notice = signal('');
  /** What Accept selected and load data is doing, shown under the button, where the person is looking. */
  protected readonly loadNotice = signal('');
  /** The load's releases done and in all, once the server has listed them. */
  protected readonly progress = signal<{ readonly done: number; readonly total: number } | null>(
    null,
  );

  /** The licenses not held whose every statement is ticked. */
  protected readonly chosen = computed(() =>
    this.licenses().filter(
      (l) =>
        !l.holds &&
        !l.waiting &&
        l.text !== null &&
        l.statements.length > 0 &&
        l.statements.every((_, i) => this.ticked()[l.id]?.[i] === true),
    ),
  );

  protected readonly chosenNames = computed(() =>
    this.chosen()
      .map((l) => l.name)
      .join(', '),
  );

  /** A chosen license that needs another one neither held nor chosen. */
  protected readonly missing = computed(() => {
    for (const l of this.chosen()) {
      const needed = l.requires;
      if (
        needed &&
        !this.licenses().some((o) => o.id === needed && o.holds) &&
        !this.chosen().some((o) => o.id === needed)
      ) {
        return `${l.name} also needs the ${this.nameOf(needed)} license: tick its statements too.`;
      }
    }
    return null;
  });

  protected readonly channelsChanged = computed(() =>
    channelNames.some((c) => (this.serve()[c.key] ?? false) !== (this.channels()[c.key] ?? false)),
  );

  constructor() {
    this.read();
  }

  read(): void {
    this.failed.set(false);
    this.api.licenses().subscribe({
      next: (body) => {
        this.show(body);
      },
      error: () => {
        this.failed.set(true);
      },
    });
    this.api.cpt().subscribe({
      next: (cpt) => {
        this.channels.set(cpt.channels);
        this.serve.set({ ...cpt.channels });
      },
    });
  }

  protected nameOf(id: string): string {
    return this.licenses().find((l) => l.id === id)?.name ?? id;
  }

  protected tick(license: License, index: number, on: boolean): void {
    this.ticked.update((t) => {
      const current = t[license.id] ?? license.statements.map(() => false);
      return { ...t, [license.id]: current.map((v, i) => (i === index ? on : v)) };
    });
  }

  protected setChannel(key: keyof Channels, on: boolean): void {
    this.serve.update((c) => ({ ...c, [key]: on }));
  }

  protected withdraw(license: License): void {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    this.notice.set('');
    this.api.withdrawLicense(license.id).subscribe({
      next: (body) => {
        this.busy.set(false);
        this.show(body);
        this.notice.set(
          `${license.name}: withdrawn. Its content stops being used within a minute.`,
        );
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.notice.set(refusal(error));
      },
    });
  }

  protected async acceptAndLoad(): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    this.notice.set('');
    this.progress.set(null);
    const choices = this.chosen().map((l) => ({
      license: l.id,
      textSha256: l.textSha256 ?? '',
      confirmed: [...l.statements],
    }));
    this.loadNotice.set(
      choices.length > 0
        ? `Accepting ${this.chosenNames()}…`
        : 'Saving where CPT content is served…',
    );
    try {
      if (choices.length > 0) {
        this.show(await firstValueFrom(this.api.acceptLicenses({ choices })));
      }
      if (this.channelsChanged()) {
        const cpt = await firstValueFrom(this.api.channels(this.serve()));
        this.channels.set(cpt.channels);
        this.serve.set({ ...cpt.channels });
      }
    } catch (error) {
      this.loadNotice.set(refusal(error));
      this.busy.set(false);
      return;
    }

    const accepted = choices.length > 0 ? 'Accepted. ' : 'Saved. ';
    this.loadNotice.set(`${accepted}Asking to load all of ${String(this.year)}…`);
    try {
      const end = await this.loads.follow({ year: this.year }, (status) => {
        const done = status.releases.filter((r) => r.status !== 'loading').length;
        this.progress.set({ done, total: status.releases.length });
        this.loadNotice.set(
          status.status === 'loading'
            ? `${accepted}Loading all of ${String(this.year)}: ${String(done)} of ${String(status.releases.length)} releases done. The load runs on the server, so you can leave this page; the Medicare data page shows it.`
            : `${accepted}All of ${String(this.year)}: ${loadOutcome(status)}`,
        );
      });
      this.loadNotice.set(`${accepted}All of ${String(this.year)}: ${loadOutcome(end)}`);
    } catch (error) {
      // Such as a year already loaded: what the licenses add still loads within about a minute.
      this.loadNotice.set(`${accepted}${loadFailure(error)}`);
    } finally {
      this.busy.set(false);
      this.progress.set(null);
    }
  }

  private show(body: Schemas['LicensesBody']): void {
    this.licenses.set(body.licenses);
    this.ticked.set({});
  }
}
