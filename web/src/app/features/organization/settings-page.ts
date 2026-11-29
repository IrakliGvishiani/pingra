import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Router } from '@angular/router';
import { Observable, firstValueFrom } from 'rxjs';
import { MemberDto } from '../../core/api/models';
import { OrganizationApi } from '../../core/api/organization-api';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { OrganizationsStore } from '../../core/organizations/organizations.store';
import { can } from '../../core/organizations/permissions';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { FormError } from '../../core/ui/form-error';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';
import { SLUG_PATTERN } from '../organizations/slug';

@Component({
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatSelectModule, MatButton, FormError, StatePanel],
  template: `
    <h1>Settings</h1>
    @if (!allowed()) {
      <p role="status">Only Owners can change the settings of an organization.</p>
    } @else {
      <section aria-labelledby="general">
        <h2 id="general">General</h2>
        <form class="narrow" [formGroup]="form" (ngSubmit)="save()" novalidate>
          <app-form-error [error]="submission.error()" />
          <mat-form-field>
            <mat-label>Name</mat-label>
            <input matInput formControlName="name" />
            <mat-error><app-form-error [control]="form.controls.name" /></mat-error>
          </mat-form-field>
          <mat-form-field>
            <mat-label>Address</mat-label>
            <span matTextPrefix>/o/</span>
            <input matInput formControlName="slug" autocomplete="off" />
            <mat-hint>Old links stop working when you change it.</mat-hint>
            <mat-error><app-form-error [control]="form.controls.slug" /></mat-error>
          </mat-form-field>
          <button matButton="filled" type="submit" [disabled]="submission.busy()">Save</button>
        </form>
      </section>

      <section aria-labelledby="transfer">
        <h2 id="transfer">Transfer ownership</h2>
        <app-state-panel
          [loading]="members.loading()"
          [error]="members.error()"
          [empty]="candidates().length === 0"
          emptyText="Invite someone first. Ownership can only go to another member."
          (retry)="loadMembers()"
        >
          <div class="inline">
            <mat-form-field>
              <mat-label>New owner</mat-label>
              <mat-select [value]="newOwner()" (selectionChange)="newOwner.set($event.value)">
                @for (member of candidates(); track member.userId) {
                  <mat-option [value]="member.userId">{{ member.displayName }} ({{ member.email }})</mat-option>
                }
              </mat-select>
            </mat-form-field>
            <button matButton="outlined" type="button" [disabled]="newOwner() === null || busy()" (click)="transfer()">
              Transfer
            </button>
          </div>
        </app-state-panel>
      </section>

      <section aria-labelledby="delete">
        <h2 id="delete">Delete organization</h2>
        <p>This deletes the organization with all its data. It cannot be undone.</p>
        <button matButton="outlined" class="danger" type="button" [disabled]="busy()" (click)="remove()">
          Delete organization
        </button>
      </section>
    }
  `,
})
export class SettingsPage {
  private readonly api = inject(OrganizationApi);
  private readonly auth = inject(AuthService);
  private readonly current = inject(CurrentOrganization);
  private readonly store = inject(OrganizationsStore);
  private readonly errors = inject(OrganizationErrors);
  private readonly confirm = inject(ConfirmService);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);

  protected readonly form = inject(NonNullableFormBuilder).group({
    name: ['', [Validators.required, Validators.maxLength(100)]],
    slug: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(50), Validators.pattern(SLUG_PATTERN)]],
  });
  protected readonly submission = new Submission(this.form);
  protected readonly members = new Loadable<readonly MemberDto[]>();
  protected readonly newOwner = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly allowed = computed(() => can(this.current.role(), 'update'));
  protected readonly candidates = computed(() =>
    (this.members.value() ?? []).filter((m) => m.userId !== this.auth.claims()?.userId),
  );
  private readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  constructor() {
    effect(() => {
      if (this.organizationId() !== null && this.allowed()) {
        untracked(() => {
          const { name = '', slug = '' } = this.current.organization() ?? {};
          this.form.reset({ name, slug });
          this.newOwner.set(null);
          this.loadMembers();
        });
      }
    });
  }

  protected loadMembers(): void {
    const id = this.organizationId();
    if (id !== null) {
      void this.members.load(this.api.members(id));
    }
  }

  protected async save(): Promise<void> {
    const id = this.organizationId();
    if (id === null) {
      return;
    }

    const result = await this.submission.run(() => this.api.update(id, this.form.getRawValue()));
    if (result) {
      this.toast.show('The settings were saved.');
      await this.store.refresh().catch(() => undefined);
      await this.current.reload().catch(() => undefined);
      await this.router.navigate(['/o', result.value.slug, 'settings']);
      return;
    }

    const error = this.submission.error();
    if (error && (error.status === 403 || error.status === 404)) {
      await this.errors.handle(error);
    }
  }

  protected async transfer(): Promise<void> {
    const member = this.candidates().find((m) => m.userId === this.newOwner());
    const confirmed =
      member !== undefined &&
      (await this.confirm.ask({
        title: 'Transfer ownership?',
        message: `${member.displayName} becomes Owner and you become Admin.`,
        action: 'Transfer',
      }));
    if (confirmed && (await this.run((id) => this.api.transferOwnership(id, member.userId)))) {
      this.toast.show(`${member.displayName} is now the Owner.`);
      await this.current.reload().catch((error: unknown) => this.errors.handle(error));
      await this.store.refresh().catch(() => undefined);
    }
  }

  protected async remove(): Promise<void> {
    const name = this.current.organization()?.name ?? '';
    const confirmed = await this.confirm.ask({
      title: `Delete ${name}?`,
      message: 'All monitors, results and members of this organization will be deleted. This cannot be undone.',
      action: 'Delete forever',
      typeToConfirm: name,
    });
    if (confirmed && (await this.run((id) => this.api.remove(id)))) {
      this.toast.show(`${name} was deleted.`);
      this.current.clear();
      await this.store.refresh().catch(() => undefined);
      await this.router.navigateByUrl('/');
    }
  }

  private async run(action: (id: string) => Observable<unknown>): Promise<boolean> {
    const id = this.organizationId();
    if (id === null || this.busy()) {
      return false;
    }

    this.busy.set(true);
    try {
      await firstValueFrom(action(id), { defaultValue: null });
      return true;
    } catch (error) {
      await this.errors.handle(error);
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
