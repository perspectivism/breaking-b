import { Component, computed, inject, signal, viewChild } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom, forkJoin } from 'rxjs';
import type { Schemas } from '../api/api';
import { Loads, loadFailure, loadOutcome } from '../core/loads';
import { focusLater } from '../shared/focus-later';
import { ReadFailed } from '../shared/read-failed';
import { Status } from '../shared/status';
import { AdminApi, refusal } from './admin-api';
import { Confirm } from './confirm';
import { channelNames, everyChannel } from './cpt-parts';
import {
  LicenseChecklist,
  acceptable,
  choiceOf,
  missingLicense,
  withdrawWords,
} from './license-checklist';

type License = Schemas['LicenseItem'];
type Channels = Schemas['CptChannels'];

interface Shown {
  readonly foundry: boolean | null;
  readonly web: boolean | null;
  readonly aiUse: readonly Schemas['AiUseBody'][];
  readonly placesOnly: boolean;
  readonly does: string;
}

/**
 * The Licenses page (CPT-04, CPT-11, CPT-12, ADR 0047, ADR 0063): the license checklist, none ticked; where CPT
 * content is shown; and one button that accepts every ticked license with those places and the AI use confirmed, all or
 * nothing, then loads the year. Breaking B never accepts on anyone's behalf.
 */
@Component({
  selector: 'app-licenses-page',
  imports: [Confirm, LicenseChecklist, ReadFailed, Status],
  styleUrl: './admin.scss',
  styles: `
    // Room for the bar and what it says, so the button above stays put as the load ends.
    .loading {
      display: flow-root;
      min-height: 7rem;

      @media (width < 40rem) {
        min-height: 12rem;
      }
    }
  `,
  template: `
    <app-confirm />
    <h1 id="licenses-title" tabindex="-1">Licenses</h1>
    <p class="intro">
      Which licensed codes Breaking B may use. Come here to accept a license, so claims with those
      codes can be priced, or to withdraw one.
    </p>
    <p class="hint">
      Some codes in Medicare's files belong to others: CPT codes to the American Medical
      Association, dental codes to the American Dental Association, provider taxonomy codes to the
      National Uniform Claim Committee. Breaking B loads and uses them only under a license you
      accept here. Tick each license you hold, or Accept all, then accept them together.
    </p>
    @if (failed()) {
      <app-read-failed
        text="The licenses could not be read."
        heading="licenses-title"
        (again)="read()"
      />
    } @else if (licenses().length === 0) {
      <p class="hint">Reading…</p>
    } @else {
      <app-license-checklist
        [licenses]="licenses()"
        [chosen]="chosenIds()"
        (chosenChange)="pick($event)"
        [busy]="busy()"
        [withdrawable]="true"
        [said]="withdrawal()"
        (withdraw)="withdraw($event)"
      />
      @if (cptOn()) {
        <fieldset>
          <legend>Show CPT codes and descriptions in</legend>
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
        @if (shown().foundry !== null) {
          <div class="check">
            <input
              id="serve-foundry"
              type="checkbox"
              [disabled]="busy()"
              [checked]="shown().foundry"
              (change)="foundry.set($any($event.target).checked)"
            />
            <label for="serve-foundry">Let your Microsoft Foundry models use CPT content</label>
          </div>
          <div class="check">
            <input
              id="serve-web-lookup"
              type="checkbox"
              [disabled]="busy()"
              [checked]="shown().web"
              (change)="web.set($any($event.target).checked)"
            />
            <label for="serve-web-lookup">Let web lookup use CPT content</label>
          </div>
        }
        <p class="hint">Untick any place where your license does not allow CPT codes.</p>
        @if (shown().aiUse.length > 0) {
          <p>The button below also confirms:</p>
          <ul>
            @for (use of shown().aiUse; track use.destination) {
              <li>{{ use.confirmed }}</li>
            }
          </ul>
        }
        <p class="hint">
          Other AI use of CPT content, uploads and removal are on the CPT content page.
        </p>
      }

      <h2>{{ shown().placesOnly ? 'Save places' : 'Accept and load' }}</h2>
      <p class="hint" id="licenses-does">{{ shown().does }}</p>
      @if (missing(); as m) {
        <p role="alert">
          <app-status kind="caution">{{ m }}</app-status>
        </p>
      }
      <button
        type="button"
        class="primary"
        [attr.aria-disabled]="!ready()"
        aria-describedby="licenses-does"
        (click)="acceptAndLoad()"
      >
        {{ shown().placesOnly ? 'Save places' : 'Accept selected and load data' }}
      </button>
      <div class="loading" [attr.aria-busy]="busy()">
        @if (busy()) {
          <!-- Without a value, the bar shows work under way whose length is not known yet. -->
          @if (progress(); as p) {
            <progress [value]="p.done" [max]="p.total" aria-label="Releases loaded"></progress>
          } @else {
            <progress aria-label="Saving"></progress>
          }
        }
        <p role="status" class="hint">{{ loadNotice() }}</p>
      </div>
    }
  `,
})
export class LicensesPage {
  protected readonly channelNames = channelNames;
  protected readonly year = new Date().getFullYear();
  private readonly api = inject(AdminApi);
  private readonly loads = inject(Loads);
  protected readonly licenses = signal<readonly License[]>([]);
  /** The IDs of the licenses ticked to accept. */
  protected readonly chosenIds = signal<readonly string[]>([]);
  private readonly channels = signal<Channels>({});
  protected readonly serve = signal<Channels>({});
  /** Each AI destination's statement, those confirmed under the license in force, and whether Foundry is connected. */
  private readonly aiStatements = signal<Schemas['CptBody']['aiStatements']>({});
  private readonly allowed = signal<readonly string[]>([]);
  /** Let the Foundry models use CPT content: on unless unticked, as in setup (CPT-05, ADR 0067). */
  protected readonly foundry = signal(true);
  /** Let web lookup use CPT content, in the same way. */
  protected readonly web = signal(true);
  /** A new CPT license ends every AI use confirmed under the one before, so it is asked for again. */
  private readonly newLicense = computed(() => this.chosenIds().includes('ama'));
  /** What the button confirms for AI (CPT-05): each use on, and not confirmed under the license in force. */
  protected readonly aiUse = computed((): Schemas['AiUseBody'][] =>
    this.cptOn()
      ? [
          ...(this.newLicense() && this.foundry() ? ['foundry'] : []),
          ...(this.serve().mcp === true ? ['mcp'] : []),
          ...(this.newLicense() && this.web() ? ['web_search'] : []),
        ]
          .filter((d) => this.newLicense() || !this.allowed().includes(d))
          .map((d) => ({ destination: d, confirmed: this.aiStatements()[d] ?? '' }))
      : [],
  );
  private readonly confirm = viewChild.required(Confirm);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly withdrawal = signal<{ readonly id: string; readonly text: string } | null>(
    null,
  );
  /** What the button is doing, shown under the button, where the person is looking. */
  protected readonly loadNotice = signal('');
  /** The load's releases done and in all, once the server has listed them. */
  protected readonly progress = signal<{ readonly done: number; readonly total: number } | null>(
    null,
  );

  /** The licenses ticked to accept, in the checklist's order. */
  protected readonly chosen = computed(() =>
    this.licenses().filter((l) => this.chosenIds().includes(l.id)),
  );

  protected readonly chosenNames = computed(() =>
    this.chosen()
      .map((l) => l.name)
      .join(', '),
  );

  /** A chosen license that needs another one neither held nor chosen. */
  protected readonly missing = computed(() => missingLicense(this.licenses(), this.chosenIds()));

  protected readonly offered = computed(() => acceptable(this.licenses()).length > 0);
  protected readonly allHeld = computed(() => this.licenses().every((l) => l.holds));

  /** The CPT license is held or ticked, so where CPT content shows can be chosen. */
  protected readonly cptOn = computed(() =>
    this.licenses().some((l) => l.id === 'ama' && (l.holds || this.chosenIds().includes(l.id))),
  );

  protected readonly channelsChanged = computed(() =>
    channelNames.some((c) => (this.serve()[c.key] ?? false) !== (this.channels()[c.key] ?? false)),
  );

  /** Where CPT content shows, or its use with AI, has something to save. */
  protected readonly changed = computed(
    () => this.cptOn() && (this.channelsChanged() || this.aiUse().length > 0),
  );

  protected readonly ready = computed(
    () => !this.busy() && (this.chosen().length > 0 || this.changed()) && this.missing() === null,
  );

  /** No license is ticked, so the button only saves where CPT content shows: that brings in no data. */
  protected readonly placesOnly = computed(
    () => this.chosen().length === 0 && this.cptOn() && (this.changed() || !this.offered()),
  );

  /** What the button does, in a sentence. */
  private readonly does = computed(() => {
    if (this.chosen().length > 0) {
      const places = this.cptOn() ? ', saves where CPT content is shown' : '';
      return `Accepts ${this.chosenNames()}${places}, then loads all of ${String(this.year)}. Files already loaded are loaded again with what the licenses add, within about a minute.`;
    }
    if (this.changed()) {
      return 'Saves where CPT content is shown.';
    }
    if (this.offered()) {
      return `Tick at least one license${this.cptOn() ? ', or change where CPT content is shown' : ''}.`;
    }
    const held = this.allHeld()
      ? 'Every license is accepted.'
      : 'No other license can be accepted yet.';
    return this.cptOn() ? `${held} You can still change where CPT content is shown.` : held;
  });

  /** The choices above the button and what it does; "foundry" and "web" are null when those are not offered. */
  private readonly now = computed((): Shown => ({
    foundry: this.newLicense() ? this.foundry() : null,
    web: this.newLicense() ? this.web() : null,
    aiUse: this.aiUse(),
    placesOnly: this.placesOnly(),
    does: this.does(),
  }));
  /** All of it as the button was pressed: until the work ends, nothing says another thing or moves the button. */
  private readonly pressed = signal<Shown | null>(null);
  protected readonly shown = computed(() => this.pressed() ?? this.now());

  constructor() {
    this.read();
  }

  read(): void {
    this.failed.set(false);
    // Shown once both are here, so no answer that comes late changes what was ticked meanwhile.
    forkJoin([this.api.licenses(), this.api.cpt()]).subscribe({
      next: ([body, cpt]) => {
        this.showCpt(cpt);
        this.serve.set({ ...cpt.channels });
        this.show(body);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  /**
   * Ticking the CPT license preselects the channels, unless one is already chosen (CPT-10, ADR 0067); unticking it puts back
   * the saved ones.
   */
  protected pick(ids: readonly string[]): void {
    const before = this.newLicense();
    this.chosenIds.set(ids);
    if (before === this.newLicense()) {
      return;
    }
    if (before) {
      this.serve.set({ ...this.channels() });
      this.foundry.set(true);
      this.web.set(true);
    } else if (!channelNames.some((c) => this.serve()[c.key] === true)) {
      this.serve.set({ ...everyChannel });
    }
  }

  protected setChannel(key: keyof Channels, on: boolean): void {
    this.serve.update((c) => ({ ...c, [key]: on }));
  }

  protected async withdraw(license: License): Promise<void> {
    if (this.busy() || !(await this.confirm().ask(withdrawWords(license)))) {
      return;
    }
    this.busy.set(true);
    this.withdrawal.set(null);
    this.api.withdrawLicense(license.id).subscribe({
      next: (body) => {
        this.busy.set(false);
        this.show(body);
        if (license.id === 'ama') {
          this.allowed.set([]);
        }
        this.withdrawal.set({
          id: license.id,
          text: 'Withdrawn. Its content stops being used within a minute.',
        });
        focusLater(`license-${license.id}`);
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.withdrawal.set({ id: license.id, text: refusal(error) });
      },
    });
  }

  protected async acceptAndLoad(): Promise<void> {
    if (!this.ready()) {
      return;
    }
    this.pressed.set(this.now());
    this.busy.set(true);
    this.withdrawal.set(null);
    this.progress.set(null);
    const choices = this.chosen().map(choiceOf);
    const aiUse = this.aiUse();
    const channels = this.cptOn() ? this.serve() : null;
    const allowed = [
      ...(this.newLicense() ? [] : this.allowed()),
      ...aiUse.map((u) => u.destination),
    ];
    this.loadNotice.set(
      choices.length > 0
        ? `Accepting ${this.chosenNames()}…`
        : 'Saving where CPT content is shown…',
    );
    try {
      // All of it is saved, or none, so a refusal leaves every tick to try again.
      const saved = await firstValueFrom(this.api.acceptLicenses({ choices, channels, aiUse }));
      if (channels) {
        this.channels.set(channels);
        this.allowed.set(allowed);
      }
      this.show(saved);
    } catch (error) {
      await this.readAgain();
      this.loadNotice.set(refusal(error));
      this.done();
      return;
    }

    if (choices.length === 0) {
      this.loadNotice.set('Saved.');
      this.done();
      return;
    }

    const accepted = 'Accepted. ';
    this.loadNotice.set(`${accepted}Asking to load all of ${String(this.year)}…`);
    try {
      const end = await this.loads.follow({ year: this.year }, (status) => {
        const done = status.releases.filter((r) => r.status !== 'loading').length;
        this.progress.set({ done, total: status.releases.length });
        this.loadNotice.set(
          status.status === 'loading'
            ? `${accepted}Loading all of ${String(this.year)}: ${String(done)} of ${String(status.releases.length)} files loaded. The load runs on the server, so you can leave this page; the Medicare data page shows it.`
            : `${accepted}All of ${String(this.year)}: ${loadOutcome(status)}`,
        );
      });
      this.loadNotice.set(`${accepted}All of ${String(this.year)}: ${loadOutcome(end)}`);
    } catch (error) {
      // The licenses are saved, so ingestion loads what they add whatever became of this request: nothing to try again.
      const why =
        error instanceof HttpErrorResponse && error.status === 400 ? `${loadFailure(error)} ` : '';
      this.loadNotice.set(
        `${accepted}${why}What the licenses add loads in the background within about a minute.`,
      );
    } finally {
      this.done();
      this.progress.set(null);
    }
  }

  private done(): void {
    this.busy.set(false);
    this.pressed.set(null);
  }

  /**
   * After a refusal: a text may have changed, or another Admin may have accepted a license. The page shows what is so now,
   * and every tick stays that was given to a license still to be accepted, with the text it was given to.
   */
  private async readAgain(): Promise<void> {
    try {
      const [body, cpt] = await firstValueFrom(forkJoin([this.api.licenses(), this.api.cpt()]));
      const [before, foundry, web] = [this.chosen(), this.foundry(), this.web()];
      const held = this.licenses().some((l) => l.id === 'ama' && l.holds);
      this.showCpt(cpt);
      this.show(body);
      this.chosenIds.set(
        this.licenses()
          .filter(
            (l) => !l.holds && before.some((b) => b.id === l.id && b.textSha256 === l.textSha256),
          )
          .map((l) => l.id),
      );
      this.foundry.set(foundry);
      this.web.set(web);
      if (!held && this.licenses().some((l) => l.id === 'ama' && l.holds)) {
        this.serve.set({ ...cpt.channels });
      }
    } catch {
      // What is shown stands; the refusal says what to do.
    }
  }

  private showCpt(cpt: Schemas['CptBody']): void {
    this.aiStatements.set(cpt.aiStatements);
    this.allowed.set(cpt.ai.map((a) => a.destination));
    this.channels.set(cpt.channels);
  }

  private order: readonly string[] = [];

  private show(body: Schemas['LicensesBody']): void {
    // Those still to be accepted come first: they are what a person comes here for. Once shown, each stays where it is.
    if (this.order.length === 0) {
      this.order = [...body.licenses]
        .sort((a, b) => Number(a.holds) - Number(b.holds))
        .map((l) => l.id);
    }
    const at = (l: License) => (this.order.indexOf(l.id) + 1 || Infinity) - 1;
    this.licenses.set([...body.licenses].sort((a, b) => at(a) - at(b)));
    this.chosenIds.set([]);
    this.foundry.set(true);
    this.web.set(true);
  }
}
