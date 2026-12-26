import { Component, computed, inject, signal } from '@angular/core';
import { GlossaryService, anchor } from '../core/glossary';

/** The glossary (GLOS-02): every term with its full name, definition, explanation and CMS sources, searchable. */
@Component({
  selector: 'app-glossary',
  styleUrl: './glossary.scss',
  template: `
    <h1>Glossary</h1>
    <label for="glossary-search" [class.screen-only]="query() === ''">Search the glossary</label>
    <input
      id="glossary-search"
      [class.screen-only]="query() === ''"
      type="search"
      autocomplete="off"
      [value]="query()"
      (input)="query.set($any($event.target).value)"
    />
    <p class="count" role="status">
      @if (terms(); as all) {
        {{ shown().length }} of {{ all.length }} terms
      }
    </p>
    @if (terms() === null) {
      <p class="hint">Reading the glossary…</p>
    }
    <dl>
      @for (term of shown(); track term.term) {
        <div class="entry" [id]="anchor(term.term)" tabindex="-1">
          <dt>
            {{ term.term }}
            @if (term.fullName) {
              <span class="full">{{ term.fullName }}</span>
            }
          </dt>
          <dd>
            <p>{{ term.definition }}</p>
            <p>{{ term.explanation }}</p>
            <ul class="sources">
              @for (source of term.sources; track source.url) {
                <li>
                  <a [href]="source.url" rel="noopener noreferrer" target="_blank">{{
                    source.title
                  }}</a>{{ source.section ? ', ' + source.section : '' }}
                  <span class="hint">(retrieved {{ source.retrieved }})</span>
                </li>
              }
            </ul>
          </dd>
        </div>
      }
    </dl>
  `,
})
export class Glossary {
  private readonly glossary = inject(GlossaryService);
  protected readonly terms = this.glossary.terms;
  protected readonly anchor = anchor;
  protected readonly query = signal('');
  protected readonly shown = computed(() => {
    const words = this.query().trim().toLowerCase();
    const all = this.terms() ?? [];
    return words === ''
      ? all
      : all.filter((t) =>
          [t.term, t.fullName ?? '', t.definition, t.explanation].some((text) =>
            text.toLowerCase().includes(words),
          ),
        );
  });
}
