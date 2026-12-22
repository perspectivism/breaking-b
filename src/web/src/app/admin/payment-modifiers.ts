import { Component, inject, signal } from '@angular/core';
import type { Schemas } from '../api/api';
import { AccountService } from '../core/account';
import { Status, type StatusKind } from '../shared/status';
import { when } from '../shared/when';
import { AdminApi, refusal } from './admin-api';

type Role = Schemas['PaymentModifierState'];

const manualNames: Readonly<Record<string, string>> = {
  'claims-manual-12': 'Claims Processing Manual, chapter 12',
  'claims-manual-23': 'Claims Processing Manual, chapter 23',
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
  'transmittal-14517': 'Transmittal R14071OTN',
};

/**
 * The modifiers that trigger a payment rule (ADR 0021): what CMS's manuals say, beside what an Admin confirmed. They
 * are CPT content, so they show only while it is enabled. Every role is confirmed at once.
 */
@Component({
  selector: 'app-payment-modifiers',
  imports: [Status],
  styleUrl: './admin.scss',
  template: `
    <h2>Payment modifiers</h2>
    @if (body(); as b) {
      @if (b.enabled) {
        <p class="hint">
          Read from CMS’s manuals and instructions when they change. Check each against CMS’s words,
          then confirm them all; pricing uses only confirmed modifiers. Separate modifiers or codes
          with commas; leave a field empty for none. Until every list of preventive services has its
          codes, what Medicare and the patient pay stays unknown for other CPT codes.
        </p>
        <div class="scroll" tabindex="0" role="region" aria-label="Payment modifiers">
          <table>
            <thead>
              <tr>
                <th scope="col">Rule</th>
                <th scope="col">CMS’s words</th>
                <th scope="col">Use</th>
                <th scope="col">Status</th>
              </tr>
            </thead>
            <tbody>
              @for (r of b.roles; track r.role) {
                <tr>
                  <th scope="row">{{ r.name }}</th>
                  <td>
                    @if (r.found.length > 0) {
                      <span class="mono">{{ r.found.join(', ') }}</span>
                      @if (r.words) {
                        <q>{{ r.words }}</q>
                      }
                      @if (r.url) {
                        <a [href]="r.url + (r.page ? '#page=' + r.page : '')" rel="noopener"
                          >{{ manualNames[r.document] ?? r.document
                          }}{{ r.section ? ', §' + r.section : ''
                          }}{{ r.page ? ', page ' + r.page : '' }}</a
                        >
                      }
                    } @else {
                      Not found in {{ manualNames[r.document] ?? r.document }}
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
                  </td>
                  <td>
                    <app-status [kind]="kinds[r.status] ?? 'muted'">{{
                      statuses[r.status]
                    }}</app-status>
                    @if (r.confirmedBy && r.confirmedAt) {
                      by {{ account.who(r.confirmedBy) }} on {{ when(r.confirmedAt) }}
                    }
                    @if (r.changedByAdmin) {
                      (differs from the manual)
                    }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        @for (w of b.warnings; track w) {
          <p>
            <app-status kind="caution">{{ w }}</app-status>
          </p>
        }
        <button type="button" (click)="confirm()">Confirm all</button>
        <p role="status" class="hint">{{ notice() }}</p>
      } @else {
        <p class="hint">Shown once CPT content is in force: they are CPT content.</p>
      }
    } @else if (failed()) {
      <p role="alert">
        <app-status kind="critical">The payment modifiers could not be read.</app-status>
      </p>
    }
  `,
})
export class PaymentModifiers {
  protected readonly when = when;
  protected readonly manualNames = manualNames;
  private readonly api = inject(AdminApi);
  protected readonly account = inject(AccountService);
  protected readonly body = signal<Schemas['PaymentModifiersBody'] | null>(null);
  protected readonly draft = signal<Record<string, string>>({});
  protected readonly failed = signal(false);
  protected readonly notice = signal('');
  protected readonly statuses: Readonly<Record<string, string>> = {
    changedByCms: 'CMS changed this; the confirmed list keeps pricing',
    confirmed: 'Confirmed',
    notRead: 'Not read yet',
    toConfirm: 'To confirm',
  };
  protected readonly kinds: Readonly<Record<string, StatusKind>> = {
    changedByCms: 'caution',
    confirmed: 'neutral',
    notRead: 'muted',
    toConfirm: 'info',
  };

  constructor() {
    this.read();
  }

  /** Reads again, after a change to CPT content on the page. */
  read(): void {
    this.api.paymentModifiers().subscribe({
      next: (body) => {
        this.show(body);
      },
      error: () => {
        this.failed.set(true);
      },
    });
  }

  protected edit(role: string, value: string): void {
    this.draft.update((d) => ({ ...d, [role]: value }));
  }

  protected confirm(): void {
    this.notice.set('');
    const modifiers: Record<string, string[]> = {};
    for (const [role, text] of Object.entries(this.draft())) {
      modifiers[role] = text
        .split(',')
        .map((m) => m.trim().toUpperCase())
        .filter((m) => m !== '');
    }
    this.api.confirmPaymentModifiers(modifiers).subscribe({
      next: (body) => {
        this.show(body);
        this.notice.set('Confirmed. Pricing uses them now.');
      },
      error: (error: unknown) => {
        this.notice.set(refusal(error));
      },
    });
  }

  private show(body: Schemas['PaymentModifiersBody']): void {
    this.failed.set(false);
    this.body.set(body);
    this.draft.set(
      Object.fromEntries(
        body.roles.map((r: Role) => [r.role, (r.confirmed ?? r.found).join(', ')]),
      ),
    );
  }
}
