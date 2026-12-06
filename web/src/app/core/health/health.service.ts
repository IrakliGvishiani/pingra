import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** Shape of the API's public /health/live and /health/ready answers: the status only (details are on the management port). */
export interface HealthResponse {
  status: 'Healthy' | 'Degraded' | 'Unhealthy';
}

@Injectable({ providedIn: 'root' })
export class HealthService {
  private readonly http = inject(HttpClient);

  /** Relative URL: the dev server proxies it to the API (proxy.conf.json). */
  live(): Observable<HealthResponse> {
    return this.http.get<HealthResponse>('/health/live');
  }
}
