import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, input, linkedSignal, model, output } from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { Fold } from '../shared/fold';
import { Status } from '../shared/status';
import { when } from '../shared/when';
import type { ConfirmWords } from './confirm';

type License = Schemas['LicenseItem'];

/** The licenses that can be accepted now: not held, with their text read. */
export function acceptable(licenses: readonly License[]): readonly License[] {
  return licenses.filter(
    (l) => !l.holds && !l.waiting && l.text !== null && l.statements.length > 0,
  );
}

/** A chosen license that needs another one neither held nor chosen, as a sentence; null when none does. */
export function missingLicense(
  licenses: readonly License[],
  chosen: readonly string[],
): string | null {
  const name = (id: string): string => licenses.find((l) => l.id === id)?.name ?? id;
  for (const l of licenses.filter((o) => chosen.includes(o.id))) {
    const needed = l.requires;
    if (needed && !chosen.includes(needed) && !licenses.some((o) => o.id === needed && o.holds)) {
      return `${l.name} also needs the ${name(needed)} license: accept it too.`;
    }
  }
  return null;
}

/** Asks before a license is withdrawn: one press ends it, and having it back takes accepting it and loading its files. */
export function withdrawWords(license: Pick<License, 'id' | 'name' | 'covers'>): ConfirmWords {
  const ai = license.id === 'ama' ? ' Permission to use CPT content with AI ends too.' : '';
  return {
    heading: `Withdraw ${license.name}?`,
    text:
      `Within a minute, nobody here can use what this license covers: ${license.covers}.${ai} ` +
      'To use it again, you must accept the license again and wait for its files to load again.',
    stay: 'Keep the license',
    go: 'Withdraw the license',
  };
}

/** What accepting a license sends: its text's hash and every statement it confirms (CPT-04, ADR 0063). */
export function choiceOf(license: License): Schemas['LicenseChoiceBody'] {
  return {
    license: license.id,
    textSha256: license.textSha256 ?? '',
    confirmed: [...license.statements],
  };
}

/** Whether a license still to be accepted shows another text than it did in the list before. */
function newText(license: License, before: readonly License[] | undefined): boolean {
  const shown = before?.find((b) => b.id === license.id)?.textSha256;
  return !license.holds && !!shown && shown !== license.textSha256;
}

/**
 * Every license this instance can accept (CPT-04, CPT-11, CPT-12, ADR 0047, ADR 0063): each with what it covers, its
 * text folded until asked for, and one box that accepts it and confirms its statements, which are listed beside the
 * box; Accept all ticks every box. On the Licenses page each is a row: one accepted is closed, and says who accepted
 * it. No box is ticked for anyone: Breaking B never accepts on anyone's behalf.
 */
@Component({
  selector: 'app-license-checklist',
  imports: [Fold, NgTemplateOutlet, Status],
  styleUrl: './admin.scss',
  styles: `
    .confirms ul {
      margin: var(--space-1) 0 0;
    }

    .all {
      font-weight: 600;
    }

    .license-name {
      margin: 0 0 var(--space-2);
      font-size: var(--font-size-large);
      font-weight: 600;
    }

    .said:empty {
      margin: 0;
    }

    .withdraw {
      margin: var(--space-5) 0 0;
    }
  `,
  template: `
    @if (offered().length > 1) {
      <div class="check all screen-only">
        <input
          id="accept-all"
          type="checkbox"
          [disabled]="busy()"
          [checked]="allChosen()"
          [indeterminate]="chosen().length > 0 && !allChosen()"
          (change)="chooseAll($any($event.target).checked)"
        />
        <label for="accept-all">Accept all {{ offered().length }} licenses</label>
      </div>
    }
    @for (l of licenses(); track l.id) {
      @if (withdrawable()) {
        <section [attr.aria-labelledby]="'license-' + l.id">
          <app-fold
            [name]="'license-' + l.id"
            [heading]="l.name"
            [level]="level()"
            [open]="opened(l)"
            (openChange)="fold(l.id, $event)"
          >
            <ng-container answer>
              @if (!l.holds && chosen().includes(l.id)) {
                Ticked, not accepted yet
              } @else if (renewed().has(l.id)) {
                <app-status kind="caution">New text: read it, then tick it again</app-status>
              } @else {
                <ng-container
                  [ngTemplateOutlet]="state"
                  [ngTemplateOutletContext]="{ $implicit: l }"
                />
                @if (!l.holds && !l.withdrawn && !l.waiting) {
                  Not accepted
                }
              }
            </ng-container>
            <!-- What withdrawing it came to, in its own row: the page is several screens long. -->
            <p role="status" class="said">{{ said()?.id === l.id ? said()?.text : '' }}</p>
            <ng-container [ngTemplateOutlet]="terms" [ngTemplateOutletContext]="{ $implicit: l }" />
          </app-fold>
        </section>
      } @else {
        <section class="card" [attr.aria-labelledby]="'license-' + l.id">
          <p
            class="license-name"
            role="heading"
            tabindex="-1"
            [attr.aria-level]="level()"
            [id]="'license-' + l.id"
          >
            {{ l.name }}
          </p>
          <!-- An unticked box says Not accepted already, so only a state the box cannot show is said. -->
          @if ((l.holds && l.held) || l.withdrawn || l.waiting) {
            <p>
              <ng-container
                [ngTemplateOutlet]="state"
                [ngTemplateOutletContext]="{ $implicit: l }"
              />
            </p>
          }
          <ng-container [ngTemplateOutlet]="terms" [ngTemplateOutletContext]="{ $implicit: l }" />
        </section>
      }
    }

    <ng-template #state let-l>
      @if (l.holds && l.held; as h) {
        <app-status kind="neutral"
          >Accepted by {{ account.who(h.acceptedBy) }} on {{ when(h.acceptedAt) }}</app-status
        >
      } @else if (l.withdrawn) {
        <app-status kind="caution">{{ l.withdrawn }}</app-status>
      } @else if (l.waiting) {
        <app-status kind="muted">{{ l.waiting }}</app-status>
      }
    </ng-template>

    <ng-template #terms let-l>
      <p>Covers: {{ l.covers }}. Licensor: {{ l.holder }}.</p>
      @if (l.requires; as needed) {
        <p class="hint">Also needs the {{ nameOf(needed) }} license.</p>
      }
      @if (l.text) {
        <details>
          <summary>Read the license</summary>
          @if (l.sourceUrl) {
            <p class="hint">
              From <span class="mono">{{ l.sourceUrl }}</span>.
            </p>
          }
          <pre tabindex="0" [attr.aria-label]="l.name + ': license text'">{{ l.text }}</pre>
        </details>
      }
      @if (l.holds) {
        @if (withdrawable()) {
          <!-- Well below the license's text: a press meant for that must not land here. -->
          <p class="withdraw">
            <button type="button" [disabled]="busy()" (click)="withdraw.emit(l)">
              Withdraw {{ l.name }}
            </button>
          </p>
        }
      } @else if (!l.waiting && l.text) {
        <div class="check screen-only">
          <input
            type="checkbox"
            [id]="'accept-' + l.id"
            [disabled]="busy()"
            [checked]="chosen().includes(l.id)"
            [attr.aria-describedby]="'confirms-' + l.id"
            (change)="choose(l.id, $any($event.target).checked)"
          />
          <label [for]="'accept-' + l.id">I accept: {{ l.name }}</label>
        </div>
        <div class="hint confirms screen-only" [id]="'confirms-' + l.id">
          Accepting it confirms:
          <ul>
            @for (statement of l.statements; track $index) {
              <li>{{ statement }}</li>
            }
          </ul>
        </div>
      }
    </ng-template>
  `,
})
export class LicenseChecklist {
  protected readonly when = when;
  readonly licenses = input.required<readonly License[]>();
  /** The IDs of the licenses ticked to accept. */
  readonly chosen = model<readonly string[]>([]);
  readonly busy = input(false);
  /** Held licenses offer Withdraw (the Licenses page), or only say they are held (setup). */
  readonly withdrawable = input(false);
  protected readonly account = inject(AccountService);
  /** The heading level of each license's name, below the page's own headings. */
  readonly level = input(2);
  readonly withdraw = output<License>();
  /** What the last withdrawal came to, and of which license. */
  readonly said = input<{ readonly id: string; readonly text: string } | null>(null);

  protected readonly offered = computed(() => acceptable(this.licenses()));
  protected readonly allChosen = computed(
    () => this.offered().length > 0 && this.offered().every((l) => this.chosen().includes(l.id)),
  );

  /**
   * Whether each row is open: as first read, those not accepted; from then on, as the Admin leaves them, and one whose
   * text has changed since, to read it.
   */
  private readonly folded = linkedSignal<readonly License[], ReadonlyMap<string, boolean>>({
    source: this.licenses,
    computation: (list, before) =>
      new Map(
        list.map((l) => [
          l.id,
          newText(l, before?.source) || (before?.value.get(l.id) ?? !l.holds),
        ]),
      ),
  });
  /** The licenses whose text changed while the page was open, until each is accepted. */
  protected readonly renewed = linkedSignal<readonly License[], ReadonlySet<string>>({
    source: this.licenses,
    computation: (list, before) =>
      new Set(
        list
          .filter((l) => !l.holds && (before?.value.has(l.id) || newText(l, before?.source)))
          .map((l) => l.id),
      ),
  });

  protected opened(license: License): boolean {
    return this.folded().get(license.id) === true;
  }

  protected fold(id: string, open: boolean): void {
    this.folded.update((f) => new Map(f).set(id, open));
  }

  protected nameOf(id: string): string {
    return this.licenses().find((l) => l.id === id)?.name ?? id;
  }

  protected choose(id: string, on: boolean): void {
    this.chosen.update((c) => (on ? [...c, id] : c.filter((o) => o !== id)));
  }

  protected chooseAll(on: boolean): void {
    this.chosen.set(on ? this.offered().map((l) => l.id) : []);
  }
}
