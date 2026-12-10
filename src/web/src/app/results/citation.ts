import { Component, computed, inject, input, signal } from '@angular/core';
import { Status } from '../shared/status';
import { Sources } from './sources';

/**
 * Where a file came from (EXP-03): publisher, dataset, release, file, links, retrieval date and checksums, and
 * **Download archived copy** where its terms permit, or why not. Access is checked again when downloading.
 */
@Component({
  selector: 'app-citation',
  imports: [Status],
  styleUrl: './citation.scss',
  template: `
    @switch (state().kind) {
      @case ('loading') {
        <p class="hint">Reading the citation…</p>
      }
      @case ('failed') {
        <p><app-status kind="caution">The citation for this file could not be read.</app-status></p>
      }
      @default {
        @if (loaded(); as c) {
          <dl>
            <dt>Publisher</dt>
            <dd>{{ c.publisher }}</dd>
            <dt>Dataset</dt>
            <dd>{{ c.datasetTitle }}</dd>
            <dt>Release</dt>
            <dd>{{ c.release }}</dd>
            <dt>File</dt>
            <dd>
              {{ c.file }}
              @if (c.suppliedBy === 'import') {
                <app-status kind="info">Supplied by an Admin</app-status>
              }
            </dd>
            <dt>Retrieved</dt>
            <dd>{{ c.retrieved.slice(0, 10) }}</dd>
            <dt>SHA-256</dt>
            <dd class="checksum">{{ c.sha256 }}</dd>
            @if (c.filteredSha256) {
              <dt>Filtered copy SHA-256</dt>
              <dd class="checksum">{{ c.filteredSha256 }}</dd>
            }
          </dl>
          <p class="links">
            @if (c.url) {
              <a [href]="c.url" rel="noopener noreferrer" target="_blank"
                >Open at {{ c.publisher }}</a
              >
            }
            <a [href]="c.landingPage" rel="noopener noreferrer" target="_blank">Landing page</a>
            @if (c.archivedCopy.available) {
              <button type="button" (click)="download(c.file)">Download archived copy</button>
            }
          </p>
          @if (!c.archivedCopy.available) {
            <p><app-status kind="muted">No archived copy</app-status> {{ c.archivedCopy.text }}</p>
          }
          @if (refused(); as why) {
            <p role="alert"><app-status kind="critical">Download refused</app-status> {{ why }}</p>
          }
        }
      }
    }
  `,
})
export class Citation {
  readonly sourceId = input.required<string>();
  private readonly sources = inject(Sources);
  protected readonly state = computed(() => this.sources.citation(this.sourceId())());
  protected readonly loaded = computed(() => {
    const s = this.state();
    return s.kind === 'loaded' ? s.source : null;
  });
  protected readonly refused = signal<string | null>(null);

  protected async download(name: string): Promise<void> {
    this.refused.set(await this.sources.download(this.sourceId(), name));
  }
}
