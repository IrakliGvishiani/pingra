import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** Shape of the API's /health/live and /health/ready responses. */
export interface HealthResponse {
  status: 'Healthy' | 'Degraded' | 'Unhealthy';
  totalDurationMs: number;
  checks: { name: string; status: string; description: string | null; durationMs: number }[];
}

@Injectable({ providedIn: 'root' })
export class HealthService {
  private readonly http = inject(HttpClient);

  /** Relative URL: the dev server proxies it to the API (proxy.conf.json). */
  live(): Observable<HealthResponse> {
    return this.http.get<HealthResponse>('/health/live');
  }
}
