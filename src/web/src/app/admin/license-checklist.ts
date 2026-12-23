import { Component, computed, inject, input, model, output } from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { Status } from '../shared/status';
import { when } from '../shared/when';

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

/** What accepting a license sends: its text's hash and every statement it confirms (CPT-04, ADR 0063). */
export function choiceOf(license: License): Schemas['LicenseChoiceBody'] {
  return {
    license: license.id,
    textSha256: license.textSha256 ?? '',
    confirmed: [...license.statements],
  };
}

/**
 * Every license this instance can accept (CPT-04, CPT-11, CPT-12, ADR 0047, ADR 0063): each with what it covers, its
 * text folded until asked for, and one box that accepts it and confirms its statements, which are listed beside the
 * box; Accept all ticks every box. No box is ticked for anyone: Breaking B never accepts on anyone's behalf.
 */
@Component({
  selector: 'app-license-checklist',
  imports: [Status],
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
  `,
  template: `
    @if (offered().length > 1) {
      <div class="check all">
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
            @if (l.holds && l.held; as h) {
              <app-status kind="neutral"
                >Accepted by {{ account.who(h.acceptedBy) }} on {{ when(h.acceptedAt) }}</app-status
              >
            } @else if (l.withdrawn) {
              <app-status kind="caution">{{ l.withdrawn }}</app-status>
            } @else if (l.waiting) {
              <app-status kind="muted">{{ l.waiting }}</app-status>
            }
          </p>
        }
        @if (withdrawable()) {
          <!-- What withdrawing it came to, in its own card: the page is several screens long. -->
          <p role="status" class="said">{{ said()?.id === l.id ? said()?.text : '' }}</p>
        }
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
            <button type="button" [disabled]="busy()" (click)="withdraw.emit(l)">
              Withdraw {{ l.name }}
            </button>
          }
        } @else if (!l.waiting && l.text) {
          <div class="check">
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
          <div class="hint confirms" [id]="'confirms-' + l.id">
            Accepting it confirms:
            <ul>
              @for (statement of l.statements; track $index) {
                <li>{{ statement }}</li>
              }
            </ul>
          </div>
        }
      </section>
    }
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
