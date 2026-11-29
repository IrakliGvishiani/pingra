import { Component, computed, input } from '@angular/core';

/** The rules as a hint while typing. The codes of the API are the authority. */
const RULES: readonly { text: string; test: (password: string) => boolean }[] = [
  { text: 'At least 10 characters', test: (p) => p.length >= 10 },
  { text: 'An upper-case letter (A-Z)', test: (p) => /[A-Z]/.test(p) },
  { text: 'A lower-case letter (a-z)', test: (p) => /[a-z]/.test(p) },
  { text: 'A digit (0-9)', test: (p) => /[0-9]/.test(p) },
  { text: 'A symbol', test: (p) => /[^A-Za-z0-9]/.test(p) },
];

@Component({
  selector: 'app-password-rules',
  template: `
    <ul aria-label="Password rules">
      @for (rule of rules(); track rule.text) {
        <li [class.met]="rule.met">
          <span aria-hidden="true">{{ rule.met ? '✓' : '•' }}</span>
          {{ rule.text }}
          <span class="cdk-visually-hidden">{{ rule.met ? '(met)' : '(not met)' }}</span>
        </li>
      }
    </ul>
  `,
  styles: `
    ul {
      margin: 0 0 1rem;
      padding: 0;
      list-style: none;
      font-size: 0.875rem;
      color: var(--mat-sys-on-surface-variant);
    }
    .met {
      color: var(--mat-sys-primary);
    }
  `,
})
export class PasswordRules {
  readonly password = input.required<string>();
  protected readonly rules = computed(() =>
    RULES.map(({ text, test }) => ({ text, met: test(this.password()) })),
  );
}
