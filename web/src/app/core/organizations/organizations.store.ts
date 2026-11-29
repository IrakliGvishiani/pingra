import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { OrganizationSummaryDto } from '../api/models';
import { OrganizationApi } from '../api/organization-api';
import { AuthService } from '../auth/auth.service';

/** The organizations of the signed-in user. Cached, and refreshed after every change. */
@Injectable({ providedIn: 'root' })
export class OrganizationsStore {
  private readonly api = inject(OrganizationApi);
  private readonly auth = inject(AuthService);
  private readonly loaded = signal<readonly OrganizationSummaryDto[] | null>(null);

  /** Null until the list was loaded. */
  readonly organizations = this.loaded.asReadonly();

  constructor() {
    this.auth.ended.subscribe(() => this.loaded.set(null));
  }

  async ensureLoaded(): Promise<readonly OrganizationSummaryDto[]> {
    return this.loaded() ?? (await this.refresh());
  }

  async refresh(): Promise<readonly OrganizationSummaryDto[]> {
    const session = this.auth.sessionId;
    const list = await firstValueFrom(this.api.list());
    if (session === this.auth.sessionId) {
      this.loaded.set(list);
    }
    return list;
  }

  /** Asks the server again when the slug is unknown: it may be new or renamed. */
  async resolve(slug: string): Promise<OrganizationSummaryDto | null> {
    const find = (list: readonly OrganizationSummaryDto[]) => list.find((o) => o.slug === slug) ?? null;
    return find(await this.ensureLoaded()) ?? find(await this.refresh());
  }
}
