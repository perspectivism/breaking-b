import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, output, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { Fold } from '../shared/fold';
import { ReadFailed } from '../shared/read-failed';
import { Status, type StatusKind } from '../shared/status';
import { when } from '../shared/when';
import { focusLater } from '../shared/focus-later';
import { AdminApi, refusal } from './admin-api';

type Role = Schemas['PaymentModifierState'];

/** The entries of a box: upper case, without blanks. */
export function entries(text: string | undefined): string[] {
  return (text ?? '')
    .split(',')
    .map((m) => m.trim().toUpperCase())
    .filter((m) => m !== '');
}

const manualNames: Readonly<Record<string, string>> = {
  'claims-manual-04': 'Claims Processing Manual, chapter 4',
  'claims-manual-12': 'Claims Processing Manual, chapter 12',
  'claims-manual-23': 'Claims Processing Manual, chapter 23',
  'mln-1783722': 'Booklet MLN1783722, modifiers for distinct services',
  'preventive-aortic-aneurysm':
    'Medicare Preventive Services, Ultrasound Abdominal Aortic Aneurysm (AAA) Screening',
  'preventive-bone-mass': 'Medicare Preventive Services, Bone Mass Measurement',
  'preventive-colorectal': 'Medicare Preventive Services, Colorectal Cancer Screening Tests',
  'preventive-lung-cancer': 'Medicare Preventive Services, Lung Cancer Screening',
  'preventive-mammography': 'Medicare Preventive Services, Mammography Screening',
  'preventive-nutrition-therapy': 'Medicare Preventive Services, Medical Nutrition Therapy (MNT)',
  'preventive-tobacco': 'Medicare Preventive Services, Counseling to Prevent Tobacco Use',
  'transmittal-12656': 'Transmittal R11772OTN',
  'transmittal-14464': 'Transmittal R13910OTN',
  'transmittal-14447': 'Transmittal R13753CP',
  'transmittal-14517': 'Transmittal R14071OTN',
};

/** What a list leaves out because Breaking B knows it already, so a short list is not taken for the whole rule. */
const notes: Readonly<Partial<Record<string, string>>> = {
  'screening-support':
    'Only the codes the document names one by one. Breaking B already includes every CPT surgery code and G0500.',
};

/** Rules in the order a person needs them: those that ask for something first. */
const order: Readonly<Record<string, number>> = {
  changedByCms: 0,
  toConfirm: 1,
  blank: 2,
  confirmed: 3,
  notNamed: 4,
  notRead: 5,
};

/** A rule's state for the person: one saved blank although Medicare names something for it needs a look too. */
export function stateOf(role: Role): string {
  if (role.status === 'confirmed' && role.found.length > 0 && role.confirmed?.length === 0) {
    return 'blank';
  }
  // Its document was read and names nothing for it: not the same as one still to be read.
  return role.status === 'notRead' && role.readOn ? 'notNamed' : role.status;
}

/** Whether a rule has a list to look at: not one whose document names nothing for it, or is not read yet. */
export function hasList(role: Role): boolean {
  return !['notNamed', 'notRead'].includes(stateOf(role));
}

/** What a rule's box starts with: the list saved, or Medicare's before the first. */
export function given(role: Role): string {
  return (role.status === 'toConfirm' ? role.found : (role.confirmed ?? role.found)).join(', ');
}

/**
 * The modifiers and codes that trigger a payment rule (ADR 0021): what Medicare's documents say, what changed since an
 * Admin confirmed them, and the list pricing uses. They are CPT content, so they show only while it is enabled. Every
 * list is saved at once; one button takes Medicare's for all that wait.
 */
@Component({
  selector: 'app-payment-modifiers',
  imports: [Fold, NgTemplateOutlet, ReadFailed, Status],
  styleUrl: './admin.scss',
  template: `
    <app-fold name="modifiers-title" heading="Payment modifiers and code lists" [(open)]="open">
      <ng-container answer>
        @if (body()?.enabled === false) {
          Shown once you accept the license.
        } @else if (waiting().length > 0) {
          <app-status kind="caution"
            >{{ waiting().length === 1 ? '1 list waits' : waiting().length + ' lists wait' }} for
            you</app-status
          >
        } @else if (body()) {
          No list waits for you.
        }
      </ng-container>
      @if (body(); as b) {
        @if (b.enabled) {
          <p>
            Some modifiers and codes change what Medicare pays: an assistant at surgery, for
            example, is paid a share of the fee. Medicare names them in its manuals. Breaking B
            reads those manuals and fills in the lists below; you save them once, and again if
            Medicare changes them.
          </p>
          @if (waiting().length > 0) {
            <div class="notice" role="note">
              <ul>
                @for (text of summary(); track text) {
                  <li>{{ text }}</li>
                }
              </ul>
              @if (takes().length > 0) {
                <div class="actions">
                  <button
                    type="button"
                    class="primary"
                    aria-describedby="use-all-hint"
                    (click)="useAll()"
                  >
                    Use Medicare’s {{ takes().length === 1 ? 'list' : takes().length + ' lists' }}
                    and save
                  </button>
                </div>
                <p id="use-all-hint" class="hint">
                  Copies the codes and modifiers from Medicare’s documents into
                  {{ takes().length === 1 ? 'the list' : 'the ' + takes().length + ' lists' }} below
                  and saves {{ takes().length === 1 ? 'it' : 'them' }}, so claims that use
                  {{ takes().length === 1 ? 'it' : 'them' }} are priced right away. Lists you
                  changed yourself stay as they are, and you can edit any list later. If you are not
                  sure, press it: this is what Medicare publishes.
                </p>
              }
            </div>
          }
          <p role="status" class="hint" id="lists-notice" tabindex="-1">
            {{ atSave() ? '' : notice() }}
          </p>
          @if (named().length > 0) {
            <ng-container
              [ngTemplateOutlet]="table"
              [ngTemplateOutletContext]="{ $implicit: named(), label: 'Payment modifiers' }"
            />
          }
          @if (others().length > 0) {
            <!-- Most rules at first, and none asks for anything: folded, so what waits is not lost among them. -->
            <details [open]="showOthers()" (toggle)="showOthers.set($any($event.target).open)">
              <summary>{{ othersText() }}</summary>
              <ng-container
                [ngTemplateOutlet]="table"
                [ngTemplateOutletContext]="{ $implicit: others(), label: 'Rules without a list' }"
              />
            </details>
          }
          @for (w of b.warnings; track w) {
            <p>
              <app-status kind="caution">{{ w }}</app-status>
            </p>
          }
          <div class="actions">
            <button
              type="button"
              aria-describedby="save-lists-hint"
              [class.primary]="takes().length === 0"
              (click)="confirm()"
            >
              Save the lists
            </button>
          </div>
          <!-- What saving came to, where the button is: the table between here and the top is several screens long. -->
          <p role="status" id="lists-saved" tabindex="-1">
            @if (atSave() && notice()) {
              <app-status [kind]="refused() ? 'critical' : 'neutral'">{{ notice() }}</app-status>
            }
          </p>
          <!-- Under the button that asks it, which so stays where it was pressed. -->
          @if (blank().length > 0) {
            <div class="notice" role="alert">
              <p>
                Nothing is saved yet.
                {{ blank().length === 1 ? 'This list is' : 'These lists are' }}
                blank although Medicare names codes or modifiers for
                {{ blank().length === 1 ? 'it' : 'them' }}, so claims that need
                {{ blank().length === 1 ? 'it' : 'them' }} would not be priced:
                {{ blank().join('; ') }}.
              </p>
              <div class="actions">
                <button type="button" class="primary" (click)="fill(); save()">
                  Fill in Medicare’s and save
                </button>
                <button type="button" (click)="save()">Save blank</button>
              </div>
            </div>
          }
          <p id="save-lists-hint" class="hint">
            Saves every list as its box shows it now, with your own changes. Separate entries with
            commas.
          </p>
        } @else {
          <p class="hint">Shown once CPT content is in force: they are CPT content.</p>
          <p role="status" id="lists-notice" tabindex="-1">
            @if (notice()) {
              <app-status [kind]="refused() ? 'critical' : 'neutral'">{{ notice() }}</app-status>
            }
          </p>
        }
      } @else if (failed()) {
        <app-read-failed
          text="The payment modifiers could not be read."
          heading="modifiers-title"
          (again)="read()"
        />
      }
    </app-fold>

    <ng-template #table let-list let-label="label">
      <div class="scroll" tabindex="0" role="region" [attr.aria-label]="label">
        <table>
          <thead>
            <tr>
              <th scope="col">Rule</th>
              <th scope="col">Medicare’s list</th>
              <th scope="col">List pricing uses</th>
              <th scope="col">Status</th>
            </tr>
          </thead>
          <tbody>
            @for (r of rules(list); track r.role) {
              @let state = stateOf(r);
              <tr>
                <th scope="row">{{ r.name }}</th>
                <td>
                  @if (r.found.length > 0) {
                    <p class="mono">{{ r.found.join(', ') }}</p>
                  } @else {
                    <p>
                      {{
                        state === 'notRead'
                          ? 'Not read yet: '
                          : state === 'notNamed'
                            ? 'Medicare names none in '
                            : 'No longer named in '
                      }}{{ nameOf(r) }}
                    </p>
                  }
                  @if (r.status === 'changedByCms') {
                    <!-- What changed, in full, never only that something did (ADR 0021). -->
                    <dl class="changed-list">
                      <dt>Added</dt>
                      <dd class="mono">{{ (r.added ?? []).join(', ') || 'nothing' }}</dd>
                      <dt>Removed</dt>
                      <dd class="mono">{{ (r.removed ?? []).join(', ') || 'nothing' }}</dd>
                      <dt>You confirmed</dt>
                      <dd>{{ version(r.confirmedRevision, r.confirmedReadOn) }}</dd>
                      <dt>Medicare’s now</dt>
                      <dd>{{ version(r.revision, r.readOn) }}</dd>
                    </dl>
                  }
                  @if (r.url) {
                    <a
                      [href]="r.url + (r.page ? '#page=' + r.page : '')"
                      rel="noopener noreferrer"
                      target="_blank"
                      >Read it in Medicare’s document: {{ nameOf(r)
                      }}{{ r.section ? ', section ' + r.section : ''
                      }}{{ r.page ? ', page ' + r.page : '' }}</a
                    >
                  }
                  @if (notes[r.role]; as note) {
                    <p class="hint">{{ note }}</p>
                  }
                  @if (r.words) {
                    <details>
                      <summary>Medicare’s words</summary>
                      <blockquote class="their-words">“{{ r.words }}”</blockquote>
                    </details>
                  }
                </td>
                <td>
                  <label class="visually-hidden" [for]="'modifiers-' + r.role"
                    >Use for {{ r.name }}</label
                  >
                  <input
                    type="text"
                    class="mono"
                    autocomplete="off"
                    [id]="'modifiers-' + r.role"
                    [value]="draft()[r.role] ?? ''"
                    (input)="edit(r.role, $any($event.target).value)"
                  />
                  @if (r.found.length > 0 && differs(r)) {
                    @if (!draft()[r.role]) {
                      <p class="hint">Blank: a claim that needs this list is not priced.</p>
                    }
                    <button type="button" (click)="put(r.role, r.found.join(', '))">
                      Use Medicare’s list<span class="visually-hidden"> for {{ r.name }}</span>
                    </button>
                  } @else if (r.status === 'changedByCms' && r.found.length === 0) {
                    @if (draft()[r.role]) {
                      <p class="hint">Medicare names nothing here any more.</p>
                      <button type="button" (click)="put(r.role, '')">
                        Clear this list<span class="visually-hidden"> for {{ r.name }}</span>
                      </button>
                    } @else {
                      <p class="hint" [id]="'put-' + r.role" tabindex="-1">
                        Cleared. Choose Save the lists to finish.
                      </p>
                    }
                  } @else if (filled().has(r.role)) {
                    <p class="hint" [id]="'put-' + r.role" tabindex="-1">
                      Medicare’s list is filled in. Choose Save the lists to finish.
                    </p>
                  }
                </td>
                <td>
                  <app-status [kind]="kinds[state] ?? 'muted'">{{ statuses[state] }}</app-status>
                  @if (r.confirmedBy && r.confirmedAt) {
                    <p class="hint">
                      @if (r.status === 'changedByCms') {
                        Pricing still uses the list saved
                      } @else {
                        Saved
                      }
                      by {{ account.who(r.confirmedBy) }} on {{ when(r.confirmedAt) }}
                    </p>
                  }
                  @if (r.changedByAdmin && state !== 'blank') {
                    <p class="hint">Differs from Medicare’s list</p>
                  }
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    </ng-template>
  `,
})
export class PaymentModifiers {
  protected readonly when = when;
  private readonly api = inject(AdminApi);
  protected readonly account = inject(AccountService);
  protected readonly body = signal<Schemas['PaymentModifiersBody'] | null>(null);
  protected readonly draft = signal<Record<string, string>>({});
  protected readonly failed = signal(false);
  /** Opens when a list starts to wait or none could be read; only the Admin closes it. */
  protected readonly open = signal(false);
  protected readonly notice = signal('');
  /** Whether the notice answers the button under the table rather than the one above it, and whether it is a refusal. */
  protected readonly atSave = signal(false);
  protected readonly refused = signal(false);
  protected readonly statuses: Readonly<Record<string, string>> = {
    blank: 'Saved blank',
    changedByCms: 'Medicare changed its list',
    confirmed: 'In use',
    notNamed: 'Not named by Medicare',
    notRead: 'Not read yet',
    toConfirm: 'Waits for you to save it',
  };
  protected readonly kinds: Readonly<Record<string, StatusKind>> = {
    blank: 'caution',
    changedByCms: 'caution',
    confirmed: 'neutral',
    notNamed: 'muted',
    notRead: 'muted',
    toConfirm: 'info',
  };
  protected readonly stateOf = stateOf;
  protected readonly notes = notes;
  /** Lists about to be saved blank although Medicare names something: asked about before anything is saved. */
  protected readonly blank = signal<readonly string[]>([]);

  protected readonly roles = computed(() =>
    [...(this.body()?.roles ?? [])].sort(
      (a, b) => (order[stateOf(a)] ?? 9) - (order[stateOf(b)] ?? 9) || a.name.localeCompare(b.name),
    ),
  );

  /** Those with a list, Medicare's or one saved here; and the rest, which no document read so far names anything for. */
  protected readonly named = computed(() => this.roles().filter(hasList));
  protected readonly others = computed(() => this.roles().filter((r) => !hasList(r)));
  protected readonly showOthers = signal(false);
  protected readonly othersText = computed(() => {
    const [all, unread] = [this.others(), this.others().filter((r) => stateOf(r) === 'notRead')];
    const rules = `${String(all.length)} ${all.length === 1 ? 'rule' : 'rules'} without a list`;
    return unread.length === 0
      ? `${rules}: Medicare’s documents name none`
      : `${rules}: ${unread.length === all.length ? '' : `${String(unread.length)} `}not read yet from Medicare’s documents`;
  });
  /** What a template's rows are, which it cannot say itself. */
  protected readonly rules = (list: unknown): readonly Role[] => list as readonly Role[];

  /** The rules for which Medicare's list is not in use, though nobody chose that. */
  protected readonly waiting = computed(() =>
    this.roles().filter(
      (r) =>
        stateOf(r) === 'changedByCms' ||
        (r.found.length > 0 && ['blank', 'toConfirm'].includes(stateOf(r))),
    ),
  );

  /** Those the button takes: all but the lists an Admin set otherwise on purpose, which the Admin decides one by one. */
  protected readonly takes = computed(() =>
    this.waiting().filter((r) => stateOf(r) !== 'changedByCms' || !r.changedByAdmin),
  );

  protected readonly summary = computed(() => {
    const count = (state: string) => this.waiting().filter((r) => stateOf(r) === state).length;
    const lists = (n: number) => (n === 1 ? '1 list' : `${String(n)} lists`);
    const [changed, first, blank] = [count('changedByCms'), count('toConfirm'), count('blank')];
    return [
      changed > 0 &&
        `Medicare changed ${lists(changed)} since you saved ${changed === 1 ? 'it' : 'them'}. What was added and removed is shown below; pricing uses your saved ${changed === 1 ? 'list' : 'lists'} until you save again.`,
      first > 0 &&
        `${lists(first)} ${first === 1 ? 'waits' : 'wait'} for you to save ${first === 1 ? 'it' : 'them'}. Until then, claims that need ${first === 1 ? 'it' : 'them'} are not priced.`,
      blank > 0 &&
        `${lists(blank)} ${blank === 1 ? 'is' : 'are'} saved blank although Medicare names codes or modifiers for ${blank === 1 ? 'it' : 'them'}. Claims that need ${blank === 1 ? 'it' : 'them'} are not priced.`,
    ].filter((t) => t !== false);
  });

  /** A save was refused, so what the page says of the license may be out of date. */
  readonly turnedDown = output();

  /** Whether a box holds something not saved. */
  readonly changed = computed(
    () =>
      this.body()?.enabled === true &&
      this.roles().some((r) => (this.draft()[r.role] ?? '') !== given(r)),
  );

  /** A save is on its way, so a second press sends nothing. */
  private saving = false;

  constructor() {
    this.read();
  }

  /**
   * Reads again, after a change to CPT content on the page: what is typed here and not saved stays, unless `fresh` asks
   * for the boxes as they are now.
   */
  read(fresh = false, then: () => void = () => undefined): void {
    this.failed.set(false);
    this.api.paymentModifiers().subscribe({
      next: (body) => {
        this.show(body, !fresh);
        then();
      },
      error: () => {
        this.failed.set(true);
        this.open.set(true);
      },
    });
  }

  protected nameOf(role: Role): string {
    return manualNames[role.document] ?? role.document;
  }

  /** "Rev. 1, read on 2026-11-02". */
  protected version(
    revision: string | null | undefined,
    readOn: string | null | undefined,
  ): string {
    return (
      [revision, readOn && `read on ${readOn}`].filter(Boolean).join(', ') ||
      'a version not recorded'
    );
  }

  /** Whether the box holds something else than Medicare's list. */
  protected differs(role: Role): boolean {
    return entries(this.draft()[role.role]).join() !== role.found.join();
  }

  /** Takes Medicare's list for every rule that waits, and saves. */
  protected useAll(): void {
    this.fill(this.takes());
    this.save(false);
  }

  /** Puts Medicare's list in the boxes of these rules, or of every blank one. */
  protected fill(roles?: readonly Role[]): void {
    const chosen = roles ?? this.roles().filter((r) => entries(this.draft()[r.role]).length === 0);
    this.draft.update((d) => ({
      ...d,
      ...Object.fromEntries(chosen.map((r) => [r.role, r.found.join(', ')])),
    }));
  }

  /** The boxes a button filled in since the last save, which say what is left to do. */
  protected readonly filled = signal<ReadonlySet<string>>(new Set());

  /** What a button in the row puts in its box. The button goes away, so a keyboard goes to what it did. */
  protected put(role: string, value: string): void {
    this.edit(role, value);
    this.filled.update((f) => new Set(f).add(role));
    focusLater(`put-${role}`);
  }

  /** What the last save came to says nothing about what the boxes hold now. */
  private forget(): void {
    if (this.atSave()) {
      this.notice.set('');
      this.refused.set(false);
    }
  }

  protected edit(role: string, value: string): void {
    this.blank.set([]);
    this.forget();
    this.draft.update((d) => ({ ...d, [role]: value }));
  }

  /** Saves what the boxes hold, after asking about any left blank although Medicare names something for it. */
  protected confirm(): void {
    this.forget();
    const blank = this.roles().filter(
      (r) => r.found.length > 0 && entries(this.draft()[r.role]).length === 0,
    );
    if (blank.length > 0) {
      this.blank.set(blank.map((r) => r.name));
      return;
    }
    this.save();
  }

  protected save(below = true): void {
    if (this.saving) {
      return;
    }
    this.saving = true;
    this.atSave.set(below);
    this.refused.set(false);
    this.blank.set([]);
    this.notice.set('Saving…');
    const modifiers = Object.fromEntries(
      Object.entries(this.draft()).map(([role, text]) => [role, entries(text)]),
    );
    const seen = Object.fromEntries(this.roles().map((r) => [r.role, r.found]));
    this.api.confirmPaymentModifiers(modifiers, seen, this.body()?.version ?? '').subscribe({
      next: (body) => {
        this.saving = false;
        this.show(body);
        this.notice.set('Saved. Pricing uses these lists within a minute.');
        focusLater(below ? 'lists-saved' : 'lists-notice');
      },
      error: (error: unknown) => {
        this.saving = false;
        const text = refusal(error);
        this.notice.set(text);
        this.refused.set(true);
        // Read since the page was opened: the boxes are filled again from what Medicare says now. The license may have
        // stopped holding, too: then the lists go, and the page says why.
        this.read(text.startsWith('Nothing was saved.'), () => {
          focusLater(below ? 'lists-saved' : 'lists-notice', 'lists-notice');
        });
        this.turnedDown.emit();
      },
    });
  }

  private show(body: Schemas['PaymentModifiersBody'], keep = false): void {
    // They are CPT content, so nothing typed stays once the license does not hold.
    const [boxes, before] = [
      this.draft(),
      this.body()?.enabled && body.enabled ? this.roles() : [],
    ];
    const typed = keep
      ? before
          .map((r) => [r.role, boxes[r.role] ?? ''] as const)
          .filter(([role, text]) => before.some((r) => r.role === role && given(r) !== text))
      : [];
    const waited = this.waiting().length > 0;
    if (this.body()?.enabled === false && body.enabled) {
      // The refusal for want of a license is over.
      this.notice.set('');
      this.refused.set(false);
    }
    this.failed.set(false);
    this.filled.update((f) => new Set([...f].filter((role) => typed.some(([r]) => r === role))));
    this.body.set(body);
    if (!waited && this.waiting().length > 0) {
      this.open.set(true);
    }
    this.draft.set({
      ...Object.fromEntries(body.roles.map((r: Role) => [r.role, given(r)])),
      ...Object.fromEntries(typed),
    });
  }
}
