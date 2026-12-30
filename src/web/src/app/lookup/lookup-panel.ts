import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  type OnInit,
} from '@angular/core';
import { catchError, forkJoin, of } from 'rxjs';
import { Api, aiProblem, type Schemas } from '../api/api';
import { DescriptionPreference } from '../core/descriptions';
import { Status } from '../shared/status';
import { when } from '../shared/when';
import { WorkingCard } from '../shared/working-card';
import { dollars } from '../results/view';

let panels = 0;

/** How long a lookup may take, in milliseconds, before its card says why. */
const patience = 8_000;

/** A date as people read it, without a time zone shift. */
function day(iso: string): string {
  return new Date(`${iso}T00:00:00Z`).toLocaleDateString('en-US', {
    year: 'numeric',
    month: 'long',
    day: 'numeric',
    timeZone: 'UTC',
  });
}

type Item = Schemas['LookupItemBody'];
type Response = Schemas['LookupResponse'];

/** The loaded codes a lookup found for a phrase, each once. */
function codesOf(outcome: Response | null): string[] {
  return [
    ...new Set((outcome?.lines ?? []).flatMap((l) => l.fields).flatMap((f) => f.codes ?? [])),
  ];
}

const fieldNames: Readonly<Record<string, string>> = {
  code: 'Code',
  description: 'Description',
  rate: 'Rate',
  priceReference: 'Price reference',
};

/** What an amount is, as the finding's record says (AI-04, PS-11). */
const amountTypes: Readonly<Record<string, string>> = {
  contractorFee: 'Contractor fee',
  feeSchedule: 'Fee schedule amount',
  paymentLimit: 'Payment limit',
  selfPayPrice: 'Self-pay price',
};

const settings: Readonly<Record<string, string>> = {
  facility: 'facility',
  nonFacility: 'non-facility',
};

const outcomeNames: Readonly<Record<string, string>> = {
  found: 'Found',
  noMatch: 'No match',
  failed: 'Lookup failed',
  skipped: 'Skipped: batch limit reached',
  notEligible: 'Not looked up',
};

/**
 * Web lookup (AI-04, PS-11): first the preview headed **Will be sent to Foundry**, listing exactly what each line
 * sends, with the backend's terms and the batch limits; nothing is sent until the user approves, and approval covers
 * only the lines still ticked, once. Then each field's outcome and the findings, apart from the estimate, each with
 * its source page, publisher, retrieval date and verification status. A rate that may enter the estimate offers
 * **Use this rate** (ENG-13), unchecked.
 */
@Component({
  selector: 'app-lookup-panel',
  imports: [Status, WorkingCard],
  styleUrl: './lookup-panel.scss',
  template: `
    <section class="lookup" [attr.aria-labelledby]="id">
      @if (outcome(); as o) {
        <h3 [id]="id" class="fade">
          {{ loaded().length > 0 ? 'Codes found' : 'Web lookup results' }}
        </h3>
        @if (approved()) {
          @for (f of failures(); track $index) {
            <p>
              <app-status kind="caution"
                >{{ outcomeName(f.status) }}{{ f.reason ? ': ' + f.reason : '' }}</app-status
              >
            </p>
          }
        }
        @for (l of approved() ? [] : o.lines; track l.line) {
          <h4>Line {{ l.line }}</h4>
          <ul>
            @for (f of l.fields; track f.field) {
              <li>
                {{ fieldName(f.field) }}: {{ outcomeName(f.status)
                }}{{ f.reason ? ': ' + f.reason : '' }}
                @if (f.cached) {
                  <span class="hint">(from earlier lookups, at no cost)</span>
                }
              </li>
            }
          </ul>
        }
        @if (loaded().length > 0) {
          <ul class="candidates" aria-label="Codes found">
            @for (code of loaded(); track code) {
              <li>
                <span class="code">{{ code }}</span>
                {{ knownCodes().get(code) }}
                @if (approval() === null) {
                  <button type="button" (click)="candidate.emit(code)">
                    Add {{ code }} to the worksheet
                  </button>
                }
              </li>
            }
          </ul>
          <p class="hint">Found by Breaking B's code search, not written by AI.</p>
        }
        @if (candidates().length > 0) {
          <h4>Codes found</h4>
          <ul class="candidates" aria-label="Codes found">
            @for (x of candidates(); track x.id) {
              <li>
                <span class="code">{{ x.code }}</span>
                @if (knownCodes().get(x.code); as local) {
                  {{ local }}
                  <span class="hint">(from Medicare data)</span>
                } @else {
                  @if (x.description) {
                    {{ x.description }}
                  }
                  <app-status [kind]="x.status === 'verified' ? 'info' : 'caution'">{{
                    x.label
                  }}</app-status>
                  <span class="hint">
                    <a [href]="x.source.url" target="_blank" rel="noopener noreferrer">{{
                      x.source.publisher
                    }}</a>
                    · retrieved {{ when(x.source.retrievedAt) }}
                  </span>
                }
                @if (approval() === null) {
                  <button type="button" (click)="candidate.emit(x.code)">
                    Add {{ x.code }} to the worksheet
                  </button>
                }
              </li>
            }
          </ul>
        }
        @for (x of others(); track x.id + ' ' + x.line) {
          <div class="finding" [class.unverified]="x.status !== 'verified'">
            <p>
              <app-status [kind]="x.status === 'verified' ? 'info' : 'caution'">{{
                x.label
              }}</app-status>
            </p>
            <p>
              <span class="code">{{ x.code }}</span>
              @if (x.description) {
                · {{ x.description }}
              }
              @if (x.amount) {
                · <span class="amount">{{ dollars(x.amount) }}</span>
                @if (x.unit) {
                  {{ x.unit }}
                }
              }
            </p>
            @if (qualifiers(x); as q) {
              <p class="hint">{{ q }}</p>
            }
            @if (x.note) {
              <p class="hint">{{ x.note }}</p>
            }
            @if (x.quote) {
              <p class="hint quote-label">The source page says:</p>
              <blockquote>{{ x.quote }}</blockquote>
            }
            @if (x.unverifiedBecause.length > 0) {
              <p class="hint">Not confirmed on the page: {{ x.unverifiedBecause.join('; ') }}.</p>
            }
            <p class="hint">
              <a [href]="x.source.url" target="_blank" rel="noopener noreferrer">{{
                x.source.publisher
              }}</a>
              · retrieved {{ when(x.source.retrievedAt) }}
            </p>
            @if (x.mayUse && x.line && approval() === null) {
              <div class="check">
                <input
                  [id]="'use-' + x.id + '-' + x.line"
                  type="checkbox"
                  [checked]="used().has(x.id + ' ' + x.line)"
                  (change)="use(x, $any($event.target).checked)"
                />
                <label [for]="'use-' + x.id + '-' + x.line">Use this rate</label>
              </div>
            }
          </div>
        }
        @if (
          o.externalFindings.length === 0 &&
          loaded().length === 0 &&
          !(approved() && failures().length > 0)
        ) {
          <p class="hint">
            @if (approved()) {
              No code matches, here or on the web. Try other words, such as the procedure and the
              part of the body.
            } @else {
              Nothing was found.
            }
          </p>
        }
      } @else if (preview(); as p) {
        <h3 [id]="id">Will be sent to Foundry</h3>
        <p>Foundry may search the web using these details.</p>
        <p class="hint">
          <a [href]="p.backend.terms" target="_blank" rel="noopener noreferrer"
            >{{ p.backend.name }} terms</a
          >
        </p>
        @for (l of p.lines; track l.line) {
          <fieldset>
            <legend>
              <span class="check">
                <input
                  [id]="'send-' + l.line"
                  type="checkbox"
                  [checked]="!unticked().has(l.line)"
                  [disabled]="!eligible(l) || approval() !== null"
                  (change)="tick(l.line, $any($event.target).checked)"
                />
                <label [for]="'send-' + l.line">Line {{ l.line }}</label>
              </span>
            </legend>
            <ul>
              @for (f of l.fields; track f.field) {
                <li>
                  {{ fieldName(f.field) }}:
                  @if (f.status === 'eligible') {
                    @if (f.cached) {
                      found earlier, nothing is sent
                    } @else {
                      sends
                      @for (s of sent(f); track s[0]; let last = $last) {
                        {{ s[0] }} “{{ s[1] }}”{{ last ? '' : ',' }}
                      }
                    }
                  } @else {
                    not looked up{{ f.reason ? ': ' + f.reason : '' }}
                  }
                </li>
              }
            </ul>
          </fieldset>
        }
        <p class="hint">
          This lookup may send up to {{ p.limits.batchRequests }} requests.
          @if (p.limits.usage === 'reported') {
            It stops starting requests after {{ p.limits.batchSearches }} billable searches;
            requests already sent can pass that.
          } @else {
            Usage unknown.
          }
        </p>
        @if (approval() !== null && status() !== 'pending') {
          <p>
            <app-status kind="muted">{{
              status() === 'expired'
                ? 'This lookup expired before it was approved. Ask your agent to request it again.'
                : 'This lookup was approved already.'
            }}</app-status>
          </p>
        } @else {
          <div class="actions">
            <button type="button" (click)="closed.emit()">
              {{ approval() === null ? 'Cancel' : 'Not now' }}
            </button>
            <button
              type="button"
              class="primary"
              [disabled]="busy() || (approval() === null && chosen().length === 0)"
              (click)="approve()"
            >
              Approve and look up
            </button>
          </div>
        }
      }
      <div role="status">
        @if (busy()) {
          @if (approved() || preview()) {
            <app-working-card [doing]="doing()" />
          } @else {
            <p class="hint">Preparing the preview…</p>
          }
        }
        @if (problem()) {
          <p>
            <app-status kind="muted">{{ problem() }}</app-status>
          </p>
        }
      </div>
    </section>
  `,
})
export class LookupPanel implements OnInit {
  /** The priced request, for description and rate lookups. */
  readonly request = input<Schemas['PriceRequestBody'] | null>(null);
  readonly items = input.required<readonly Item[]>();
  /** The person approved exactly these items where they are shown, so the lookup runs at once, without a preview. */
  readonly approved = input(false);
  /**
   * A lookup an agent asked for (MCP-01): its preview and status come from the approval, approving confirms it as
   * listed, and the agent reads the outcome with the approval ID.
   */
  readonly approval = input<string | null>(null);
  /** Local descriptions by code: a candidate Breaking B already knows shows its local data (AI-04). */
  readonly known = input<ReadonlyMap<string, string>>(new Map());
  readonly closed = output();
  /** A code chosen to add to the worksheet. */
  readonly candidate = output<string>();
  /** A finding chosen with Use this rate, or set aside (ENG-13). */
  readonly rate = output<{ readonly finding: Schemas['FindingBody']; readonly use: boolean }>();

  private readonly api = inject(Api);
  private readonly descriptions = inject(DescriptionPreference);
  protected readonly id = `lookup-heading-${String(++panels)}`;
  protected readonly preview = signal<Response | null>(null);
  protected readonly outcome = signal<Response | null>(null);
  protected readonly unticked = signal<ReadonlySet<string>>(new Set());
  protected readonly used = signal<ReadonlySet<string>>(new Set());
  protected readonly busy = signal(false);
  /** An agent's lookup: pending, confirmed or expired. */
  protected readonly status = signal<string | null>(null);
  protected readonly problem = signal('');
  /** What is happening while a lookup runs; another line once it takes long, since the web may then be searched. */
  protected readonly doing = computed(() =>
    this.approved()
      ? this.long()
        ? 'Still looking. This can include a search of the web…'
        : 'Looking for matching codes…'
      : 'Reading CMS and Medicare contractor websites…',
  );
  private readonly long = signal(false);
  /** The candidates Breaking B has in its Medicare data, by code, found after the lookup (AI-04). */
  private readonly local = signal<ReadonlyMap<string, string>>(new Map());
  protected readonly knownCodes = computed(
    () => new Map([...this.known().entries(), ...this.local().entries()]),
  );
  protected readonly dollars = dollars;
  protected readonly when = when;

  /** Code findings for a phrase: candidates, at most five, distinct (AI-04). */
  protected readonly candidates = computed(() =>
    (this.outcome()?.externalFindings ?? [])
      .filter((x, i, all) => x.kind === 'code' && all.findIndex((y) => y.id === x.id) === i)
      .slice(0, 5),
  );
  /** The codes loaded in Breaking B that are for the words looked up: then the web was not searched. */
  protected readonly loaded = computed(() => codesOf(this.outcome()));
  protected readonly others = computed(() =>
    (this.outcome()?.externalFindings ?? []).filter((x) => x.kind !== 'code'),
  );

  /** The items approval covers: the lines still ticked, with only their eligible fields. */
  protected readonly chosen = computed(() => {
    const p = this.preview();
    if (!p) {
      return [];
    }
    return this.items().flatMap((item) => {
      const line = p.lines.find((l) => l.line === item.line);
      const fields = (line?.fields ?? [])
        .filter((f) => f.status === 'eligible')
        .map((f) => f.field);
      return this.unticked().has(item.line ?? '') || fields.length === 0
        ? []
        : [{ ...item, fields }];
    });
  });

  /** What did not work in a lookup without a preview. */
  protected readonly failures = computed(() =>
    (this.outcome()?.lines ?? [])
      .flatMap((l) => l.fields)
      .filter((f) => f.status !== 'found' && f.status !== 'noMatch'),
  );

  constructor() {
    effect((cleanup) => {
      if (this.busy()) {
        const timer = setTimeout(() => {
          this.long.set(true);
        }, patience);
        cleanup(() => {
          clearTimeout(timer);
          this.long.set(false);
        });
      }
    });
  }

  // After the inputs are set: an agent's lookup reads its approval, any other asks for the preview unless approved.
  ngOnInit(): void {
    this.ask(this.approved());
  }

  protected fieldName(field: string): string {
    return fieldNames[field] ?? field;
  }

  /** What an amount is and where and when it applies: its type, place, setting, modifiers and effective dates. */
  protected qualifiers(x: Schemas['FindingBody']): string {
    if (!x.amount) {
      return '';
    }
    const from = x.effectiveFrom ? day(x.effectiveFrom) : null;
    const to = x.effectiveTo ? day(x.effectiveTo) : null;
    return [
      x.amountType ? (amountTypes[x.amountType] ?? x.amountType) : null,
      x.state ? `in ${x.state}` : null,
      x.locality ? `locality ${x.locality}` : null,
      x.setting ? (settings[x.setting] ?? null) : null,
      x.modifiers.length > 0 ? `modifiers ${x.modifiers.join(' ')}` : null,
      from && to
        ? `effective ${from} to ${to}`
        : from
          ? `effective from ${from}`
          : to
            ? `effective to ${to}`
            : null,
    ]
      .filter((part) => part !== null)
      .join(' · ');
  }

  protected outcomeName(status: string): string {
    return outcomeNames[status] ?? status;
  }

  protected eligible(line: Schemas['LookupLineBody']): boolean {
    return line.fields.some((f) => f.status === 'eligible');
  }

  protected sent(field: Schemas['LookupFieldBody']): [string, string][] {
    return Object.entries(field.sent);
  }

  protected tick(line: string, on: boolean): void {
    const next = new Set(this.unticked());
    if (on) {
      next.delete(line);
    } else {
      next.add(line);
    }
    this.unticked.set(next);
  }

  protected use(finding: Schemas['FindingBody'], on: boolean): void {
    const next = new Set(this.used());
    // One finding can serve several lines of a merged lookup; each line chooses it on its own.
    const key = `${finding.id} ${finding.line ?? ''}`;
    if (on) {
      next.add(key);
    } else {
      next.delete(key);
    }
    this.used.set(next);
    this.rate.emit({ finding, use: on });
  }

  protected approve(): void {
    this.ask(true);
  }

  private ask(approved: boolean): void {
    const approval = this.approval();
    if (approval !== null) {
      this.askApproval(approval, approved);
      return;
    }
    this.busy.set(true);
    this.problem.set('');
    const items = approved && !this.approved() ? this.chosen() : [...this.items()];
    this.api.lookup({ approved, request: this.request(), items }).subscribe({
      next: (response) => {
        this.busy.set(false);
        if (approved) {
          this.outcome.set(response);
          this.learn(
            response,
            items.find((i) => i.dateOfService)?.dateOfService ??
              new Date().toISOString().slice(0, 10),
          );
        } else {
          this.preview.set(response);
        }
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.problem.set(aiProblem(error));
      },
    });
  }

  private askApproval(id: string, confirm: boolean): void {
    this.busy.set(true);
    this.problem.set('');
    if (confirm) {
      this.api.confirmLookup(id).subscribe({
        next: (outcome) => {
          this.busy.set(false);
          this.status.set('confirmed');
          this.outcome.set(outcome);
          this.learn(outcome, new Date().toISOString().slice(0, 10));
        },
        error: (error: unknown) => {
          this.busy.set(false);
          if (error instanceof HttpErrorResponse && error.status === 409) {
            // Expired while open, or approved in another tab: show where it stands now.
            this.askApproval(id, false);
            return;
          }
          this.problem.set(aiProblem(error));
        },
      });
      return;
    }
    this.api.lookupApproval(id).subscribe({
      next: (approval) => {
        this.busy.set(false);
        this.status.set(approval.status);
        this.preview.set(approval.preview);
        this.outcome.set(approval.outcome);
        if (approval.outcome) {
          this.learn(approval.outcome, new Date().toISOString().slice(0, 10));
        }
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.problem.set(
          error instanceof HttpErrorResponse && error.status === 404
            ? 'There is no lookup waiting for you at this address. It may belong to another account.'
            : aiProblem(error),
        );
      },
    });
  }

  /**
   * Finds which candidate codes Breaking B already has on the date looked up, beyond the local matches passed in as
   * known; those show their Medicare description, not the web's (AI-04). An agent's lookup does not show its date, so
   * it uses today, the date a phrase lookup uses when none is given.
   */
  private learn(outcome: Response, date: string): void {
    const known = this.known();
    const codes = [
      ...new Set([
        ...codesOf(outcome),
        ...outcome.externalFindings.filter((x) => x.kind === 'code').map((x) => x.code),
      ]),
    ]
      .slice(0, 5)
      .filter((code) => !known.has(code));
    if (codes.length === 0) {
      return;
    }
    forkJoin(
      codes.map((code) =>
        this.api.searchCodes(code, date).pipe(catchError(() => of({ items: [] }))),
      ),
    ).subscribe((results) => {
      const found = new Map<string, string>();
      for (const [i, code] of codes.entries()) {
        const item = results[i]?.items.find((x) => x.code === code);
        if (item) {
          found.set(code, this.descriptions.primary(item));
        }
      }
      this.local.set(found);
    });
  }
}
