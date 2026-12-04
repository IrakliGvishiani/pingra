import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from '../../core/api/api-client';
import { PublicStatusPageDto } from '../../core/api/models';

/** Anonymous: the interceptor leaves calls below /public alone, so no token is sent and no session is refreshed. */
@Injectable({ providedIn: 'root' })
export class PublicStatusApi {
  private readonly api = inject(API_CLIENT);

  get(slug: string): Observable<PublicStatusPageDto> {
    return this.api.get(`/public/status/${encodeURIComponent(slug)}`);
  }
}
