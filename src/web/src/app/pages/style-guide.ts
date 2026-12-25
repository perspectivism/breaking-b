import { Component } from '@angular/core';
import { Status, StatusKind } from '../shared/status';
import { Term } from '../shared/term';

/** Every token and component in one page, in development builds only (DSN-01). */
@Component({
  selector: 'app-style-guide',
  imports: [Status, Term],
  styleUrl: './style-guide.scss',
  templateUrl: './style-guide.html',
})
export class StyleGuide {
  protected readonly colors = [
    'background',
    'surface',
    'text',
    'text-secondary',
    'line',
    'control',
    'accent',
    'on-accent',
    'highlight',
    'neutral',
    'info',
    'caution',
    'critical',
    'muted',
  ];
  protected readonly sizes = ['small', 'body', 'large', 'heading', 'amount'];
  protected readonly spaces = [1, 2, 3, 4, 5, 6, 7];
  protected readonly statuses: { kind: StatusKind; label: string }[] = [
    { kind: 'neutral', label: 'Priced' },
    { kind: 'good', label: 'Matches estimate' },
    { kind: 'info', label: 'Priced with earlier rates' },
    { kind: 'caution', label: 'Before edits' },
    { kind: 'critical', label: 'Not covered' },
    { kind: 'muted', label: 'Unavailable' },
  ];
}
