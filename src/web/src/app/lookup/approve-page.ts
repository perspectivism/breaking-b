import { Component, inject, input } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import type { Schemas } from '../api/api';
import { LookupPanel } from './lookup-panel';

/**
 * Confirming a paid web lookup an agent asked for (MCP-01, AI-04). The agent gets this page's address and can never
 * confirm it itself; its signed-in person sees exactly what would be sent and approves it once, before it expires.
 * The API answers only that person, so anyone else is told there is nothing waiting for them.
 */
@Component({
  selector: 'app-approve-page',
  imports: [LookupPanel, RouterLink],
  template: `
    <h1>Approve a web lookup</h1>
    <p>
      An agent you use asked Breaking B to look this up on the web. It is a paid lookup: nothing is
      sent until you approve it, and your approval covers this lookup once. Your agent then reads
      the results.
    </p>
    <h2>Your agent's lookup</h2>
    <app-lookup-panel [items]="none" [approval]="id()" (closed)="leave()" />
    <p><a routerLink="/">Go to the worksheet</a></p>
  `,
})
export class ApprovePage {
  /** The approval ID, from the address. */
  readonly id = input.required<string>();
  protected readonly none: readonly Schemas['LookupItemBody'][] = [];
  private readonly router = inject(Router);

  protected leave(): void {
    void this.router.navigateByUrl('/');
  }
}
