import { Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { OrganizationDto } from '../api/models';
import { OrganizationApi } from '../api/organization-api';
import { AuthService } from '../auth/auth.service';

/** The organization of the current /o/:slug route, with the caller's role in it. */
@Injectable({ providedIn: 'root' })
export class CurrentOrganization {
  private readonly api = inject(OrganizationApi);
  private readonly current = signal<OrganizationDto | null>(null);
  private selectedId: string | null = null;

  readonly organization = this.current.asReadonly();
  readonly role = computed(() => this.current()?.role ?? null);

  constructor() {
    inject(AuthService).ended.subscribe(() => this.clear());
  }

  async select(id: string): Promise<void> {
    this.selectedId = id;
    const organization = await firstValueFrom(this.api.get(id));
    // A slow answer must not replace an organization that was selected later.
    if (this.selectedId === id) {
      this.current.set(organization);
    }
  }

  async reload(): Promise<void> {
    if (this.selectedId !== null) {
      await this.select(this.selectedId);
    }
  }

  clear(): void {
    this.selectedId = null;
    this.current.set(null);
  }
}
