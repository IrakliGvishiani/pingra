import { Component, computed, input, output } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatFormField } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { MemberDto, Role } from '../../core/api/models';
import { ALL_ROLES, can, canRemove } from '../../core/organizations/permissions';

/** Presentational: shows the members and offers what the role allows. */
@Component({
  selector: 'app-member-list',
  imports: [MatButton, MatFormField, MatSelectModule],
  template: `
    <ul class="rows">
      @for (row of rows(); track row.member.userId) {
        <li>
          <div class="main">
            <strong>{{ row.member.displayName }}</strong>
            @if (row.isSelf) {
              <span class="tag">You</span>
            }
            <div class="sub">{{ row.member.email }}</div>
          </div>
          @if (canChangeRoles()) {
            <mat-form-field class="role" subscriptSizing="dynamic">
              <mat-select
                [value]="row.member.role"
                [disabled]="busy()"
                [aria-label]="'Role of ' + row.member.displayName"
                (selectionChange)="changeRole.emit({ member: row.member, role: $event.value })"
              >
                @for (role of roles; track role) {
                  <mat-option [value]="role">{{ role }}</mat-option>
                }
              </mat-select>
            </mat-form-field>
          } @else {
            <span class="tag">{{ row.member.role }}</span>
          }
          @if (row.removable) {
            <button
              matButton
              type="button"
              [disabled]="busy()"
              [attr.aria-label]="'Remove ' + row.member.displayName"
              (click)="remove.emit(row.member)"
            >
              Remove
            </button>
          }
        </li>
      }
    </ul>
  `,
})
export class MemberList {
  readonly members = input.required<readonly MemberDto[]>();
  readonly role = input.required<Role | null>();
  readonly userId = input.required<string | null>();
  readonly busy = input(false);

  readonly changeRole = output<{ member: MemberDto; role: Role }>();
  readonly remove = output<MemberDto>();

  protected readonly roles = ALL_ROLES;
  protected readonly canChangeRoles = computed(() => can(this.role(), 'change-role'));
  protected readonly rows = computed(() =>
    this.members().map((member) => {
      const isSelf = member.userId === this.userId();
      // Leaving is a separate action.
      return { member, isSelf, removable: !isSelf && canRemove(this.role(), member.role) };
    }),
  );
}
