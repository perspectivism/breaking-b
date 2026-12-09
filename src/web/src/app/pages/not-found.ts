import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';

@Component({
  selector: 'app-not-found',
  imports: [RouterLink],
  template: `
    <h1>Page not found</h1>
    <p>This address has no page. <a routerLink="/">Go to the worksheet</a>.</p>
  `,
})
export class NotFound {}
