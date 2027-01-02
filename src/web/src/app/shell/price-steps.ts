import { Component } from '@angular/core';

/** The four steps of pricing, shown on the worksheet and in its help (WS-01, DSN-03). */
@Component({
  selector: 'app-price-steps',
  styles: `
    ol {
      margin: var(--space-2) 0 0;
      padding-left: var(--space-5);
    }

    li + li {
      margin-top: var(--space-1);
    }
  `,
  template: `
    <ol>
      <li>
        Enter the ZIP code where the services were given, so the estimate uses local rates. For
        equipment, enter where the patient lives; for an ambulance, where the patient was picked up.
      </li>
      <li>
        Under Lines, search by code or by words and choose a result to add it. Import CSV and Paste
        rows add many lines at once.
      </li>
      <li>
        Give each line its date of service, and any modifiers and units. A line asks for anything
        else its code needs.
      </li>
      <li>
        Choose Price claim. The estimate shows below the lines, with every step of the calculation.
      </li>
    </ol>
  `,
})
export class PriceSteps {}
