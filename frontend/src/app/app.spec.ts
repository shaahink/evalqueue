import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { EMPTY } from 'rxjs';
import { App } from './app';
import { JobsRealtime } from './features/jobs/data/jobs-realtime';

describe('App', () => {
  it('render_NoJobs_ShowsSubmitFormAndEmptyList', async () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: JobsRealtime,
          useValue: { status: signal('live'), updates$: EMPTY, resync$: EMPTY, connect: () => {} },
        },
      ],
    });
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    TestBed.inject(HttpTestingController)
      .expectOne((r) => r.url.endsWith('/jobs'))
      .flush({ items: [], page: 1, pageSize: 20, totalCount: 0, totalPages: 0 });
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;

    expect(el.querySelector('form textarea#prompt')).not.toBeNull();
    expect(el.textContent).toContain('No jobs yet.');
    expect(el.textContent).toContain('Live');
  });
});
