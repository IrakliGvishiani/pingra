import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HomePage } from './home-page';

describe('HomePage', () => {
  let fixture: ComponentFixture<HomePage>;
  let http: HttpTestingController;

  const statusText = () =>
    (fixture.nativeElement as HTMLElement).querySelector('[data-testid="api-status"]')?.textContent?.trim();

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [HomePage],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();

    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(HomePage);
    await fixture.whenStable();
  });

  afterEach(() => http.verify());

  it('shows a loading state while the API is being checked', () => {
    http.expectOne('/health/live');
    expect(statusText()).toBe('Checking…');
  });

  it('shows the status reported by /health/live', async () => {
    const request = http.expectOne('/health/live');
    expect(request.request.method).toBe('GET');

    request.flush({ status: 'Healthy', totalDurationMs: 0, checks: [] });
    await fixture.whenStable();

    expect(statusText()).toBe('Healthy');
  });

  it('shows that the API is unreachable when the request fails', async () => {
    http.expectOne('/health/live').error(new ProgressEvent('error'));
    await fixture.whenStable();

    expect(statusText()).toBe('API unreachable');
  });

  it('shows the HTTP status when the API answers with an error', async () => {
    http.expectOne('/health/live').flush(null, { status: 502, statusText: 'Bad Gateway' });
    await fixture.whenStable();

    expect(statusText()).toBe('API responded with HTTP 502');
  });

  it('checks again when the button is clicked', async () => {
    http.expectOne('/health/live').flush({ status: 'Healthy', totalDurationMs: 0, checks: [] });
    await fixture.whenStable();

    (fixture.nativeElement as HTMLElement).querySelector('button')!.click();
    await fixture.whenStable();

    http.expectOne('/health/live').flush({ status: 'Healthy', totalDurationMs: 0, checks: [] });
  });
});
