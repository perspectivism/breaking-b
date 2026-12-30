import { Component, input, output } from '@angular/core';

/** A box in the AI settings that lets one AI use have CPT codes, with the statement that saving it confirms (CPT-05). */
@Component({
  selector: 'app-cpt-use',
  styleUrl: './admin.scss',
  template: `
    <div class="check">
      <input
        [id]="name()"
        type="checkbox"
        [attr.aria-describedby]="name() + '-confirms'"
        [checked]="ticked()"
        (change)="choose.emit($any($event.target).checked)"
      />
      <label [for]="name()">{{ text() }}</label>
    </div>
    <div class="hint" [id]="name() + '-confirms'">
      {{ without() }} Saving with it ticked confirms:
      <ul>
        <li>{{ statement() }}</li>
      </ul>
    </div>
  `,
})
export class CptUse {
  /** The box's ID. */
  readonly name = input.required<string>();
  readonly text = input.required<string>();
  /** What does not work while it is not ticked. */
  readonly without = input.required<string>();
  readonly statement = input.required<string>();
  readonly ticked = input.required<boolean>();
  readonly choose = output<boolean>();
}
