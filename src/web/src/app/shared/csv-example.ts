import { Component, computed, inject, input } from '@angular/core';
import { DOCUMENT } from '@angular/common';

/**
 * What rows to import look like (WS-05, BULK-01): an example with the names Breaking B reads, which can be downloaded and
 * filled in, before a file is chosen or rows are pasted. A bulk job's rows also name their claim.
 */
@Component({
  selector: 'app-csv-example',
  template: `
    <p>The first row names the columns. Then add one row for each service, like this:</p>
    <div class="scroll" tabindex="0" role="region" aria-label="Example rows">
      <table>
        <thead>
          <tr>
            @for (name of rows()[0]; track name) {
              <th scope="col">{{ name }}</th>
            }
          </tr>
        </thead>
        <tbody>
          @for (row of rows().slice(1); track $index) {
            <tr>
              @for (cell of row; track $index) {
                <td>{{ cell }}</td>
              }
            </tr>
          }
        </tbody>
      </table>
    </div>
    <ul>
      @if (bulk()) {
        <li>
          Each row needs a code and a date of service, and almost always a ZIP code. The rest can be
          empty.
        </li>
        <li>Rows with the same claim number, one after another, are priced as one claim.</li>
      } @else {
        <li>Each row needs a code. The rest can be empty.</li>
        <li>
          An empty ZIP code uses the claim’s. An empty date of service uses the first line’s, or
          today’s on an empty worksheet.
        </li>
      }
      <li>Put a space between two modifiers. The charge is what you billed.</li>
      <li>The columns can be in any order. Any others are ignored.</li>
    </ul>
    <button type="button" (click)="download()">Download this example</button>
  `,
  styles: `
    .scroll {
      margin: var(--space-2) 0;
      overflow-x: auto;
    }

    table {
      width: 100%;
      background: var(--color-surface);
    }

    th,
    td {
      padding: var(--space-1) var(--space-2);
      border: 1px solid var(--color-line);
      text-align: start;
    }

    td {
      font-family: var(--font-mono);
      font-size: 0.875rem;
      white-space: nowrap;
    }

    button {
      margin-block-end: var(--space-3);
    }

    p {
      margin: var(--space-2) 0;
    }

    ul {
      margin: 0 0 var(--space-3);
      padding-inline-start: var(--space-5);
    }
  `,
})
export class CsvExample {
  private readonly document = inject(DOCUMENT);

  /** The date of service the example shows, as YYYY-MM-DD. */
  readonly date = input.required<string>();
  readonly bulk = input(false);

  protected readonly rows = computed(() => exampleRows(this.date(), this.bulk()));

  protected download(): void {
    const text = this.rows()
      .map((row) => row.join(',') + '\r\n')
      .join('');
    const url = URL.createObjectURL(new Blob([text], { type: 'text/csv;charset=utf-8' }));
    const link = this.document.createElement('a');
    link.href = url;
    link.download = this.bulk() ? 'example-claims.csv' : 'example-lines.csv';
    link.click();
    URL.revokeObjectURL(url);
  }
}

/** A walker, and two boxes of test strips: Level II codes only (CPT-09). */
export function exampleRows(date: string, bulk: boolean): string[][] {
  const [year, month, day] = date.split('-').map(Number);
  const on = `${String(month)}/${String(day)}/${String(year)}`;
  const lines = [
    ['code', 'modifiers', 'units', 'date of service', 'ZIP code', 'charge'],
    ['E0143', 'NU', '1', on, '20001', '150.00'],
    ['A4253', 'NU KX', '2', on, '20001', '40.00'],
  ];
  return bulk ? lines.map((l, i) => [i === 0 ? 'claim number' : '1001', ...l]) : lines;
}
