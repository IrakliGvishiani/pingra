import { Component, computed, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { Router } from '@angular/router';
import { OrganizationApi } from '../../core/api/organization-api';
import { OrganizationsStore } from '../../core/organizations/organizations.store';
import { FormError } from '../../core/ui/form-error';
import { Submission } from '../../core/ui/submission';
import { SLUG_PATTERN, suggestSlug } from './slug';

@Component({
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatButton, FormError],
  template: `
    <h1>{{ isFirst() ? 'Create your first organization' : 'Create an organization' }}</h1>
    <p>An organization holds your monitors and your team. You become its Owner, on the Free plan.</p>
    <form class="narrow" [formGroup]="form" (ngSubmit)="submit()" novalidate>
      <app-form-error [error]="submission.error()" />
      <mat-form-field>
        <mat-label>Name</mat-label>
        <input matInput formControlName="name" autocomplete="organization" />
        <mat-error><app-form-error [control]="form.controls.name" /></mat-error>
      </mat-form-field>
      <mat-form-field>
        <mat-label>Address</mat-label>
        <span matTextPrefix>/o/</span>
        <input matInput formControlName="slug" autocomplete="off" />
        <mat-hint>3 to 50 lower-case letters, digits and single hyphens</mat-hint>
        <mat-error><app-form-error [control]="form.controls.slug" /></mat-error>
      </mat-form-field>
      <button matButton="filled" type="submit" [disabled]="submission.busy()">Create organization</button>
    </form>
  `,
})
export class CreatePage {
  private readonly api = inject(OrganizationApi);
  private readonly store = inject(OrganizationsStore);
  private readonly router = inject(Router);

  protected readonly form = inject(NonNullableFormBuilder).group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    slug: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(50), Validators.pattern(SLUG_PATTERN)]],
  });
  protected readonly submission = new Submission(this.form);
  protected readonly isFirst = computed(() => this.store.organizations()?.length === 0);

  constructor() {
    const { name, slug } = this.form.controls;
    name.valueChanges.pipe(takeUntilDestroyed()).subscribe((value) => {
      if (slug.pristine) {
        slug.setValue(suggestSlug(value));
      }
    });
    void this.store.ensureLoaded().catch(() => undefined);
  }

  protected async submit(): Promise<void> {
    const { name, slug } = this.form.getRawValue();
    const created = await this.submission.run(() => this.api.create(name, slug));
    if (created) {
      await this.store.refresh().catch(() => undefined);
      await this.router.navigate(['/o', created.value.slug]);
    }
  }
}
