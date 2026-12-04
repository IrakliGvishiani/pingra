import { Component, input } from '@angular/core';

export interface Figure {
  readonly label: string;
  readonly value: string | number;
  /** Shown when the term is hovered. */
  readonly hint?: string;
}

/** Presentational: labelled figures in a grid, as a description list. */
@Component({
  selector: 'app-figure-list',
  template: `
    <dl class="limits">
      @for (item of items(); track item.label) {
        <div>
          <dt [attr.title]="item.hint ?? null">{{ item.label }}</dt>
          <dd>{{ item.value }}</dd>
        </div>
      }
    </dl>
  `,
  styles: `
    dd {
      overflow-wrap: anywhere;
    }
  `,
})
export class FigureList {
  readonly items = input.required<readonly Figure[]>();
}
