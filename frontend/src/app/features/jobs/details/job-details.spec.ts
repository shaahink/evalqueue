import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { API_BASE_URL } from '../../../core/api/api-config';
import { JobDetails } from '../data/job.models';
import { JobDetailsPanel } from './job-details';

const details = (overrides: Partial<JobDetails> = {}): JobDetails => ({
  id: 'j1',
  status: 'Succeeded',
  provider: 'openai',
  model: 'gpt-5',
  evaluatorMetric: 'conciseness',
  attemptCount: 2,
  maxAttempts: 3,
  score: 0.82,
  createdAt: '2026-11-28T10:00:00Z',
  updatedAt: '2026-11-28T10:00:06Z',
  completedAt: '2026-11-28T10:00:06Z',
  prompt: 'Explain backoff.',
  parameters: { temperature: 0.2 },
  promptRiskSignals: ['instruction_override'],
  nextAttemptAt: '2026-11-28T10:00:03Z',
  lastError: null,
  response: {
    text: 'Wait longer each time.',
    promptTokens: 3,
    completionTokens: 5,
    latencyMs: 840,
  },
  evaluation: { metric: 'conciseness', score: 0.82, details: { wordCount: 4, targetWords: 60 } },
  attempts: [
    {
      attemptNumber: 1,
      startedAt: '2026-11-28T10:00:01Z',
      finishedAt: '2026-11-28T10:00:01Z',
      outcome: 'RetryScheduled',
      failureKind: 'Transient',
      error: 'Simulated rate limit (429).',
      retryAt: '2026-11-28T10:00:03Z',
    },
    {
      attemptNumber: 2,
      startedAt: '2026-11-28T10:00:04Z',
      finishedAt: '2026-11-28T10:00:06Z',
      outcome: 'Succeeded',
      failureKind: null,
      error: null,
      retryAt: null,
    },
  ],
  ...overrides,
});

describe('JobDetailsPanel', () => {
  let fixture: ComponentFixture<JobDetailsPanel>;
  let http: HttpTestingController;
  const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';

  beforeEach(async () => {
    TestBed.configureTestingModule({
      imports: [JobDetailsPanel],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: API_BASE_URL, useValue: 'http://api' },
      ],
    });
    fixture = TestBed.createComponent(JobDetailsPanel);
    http = TestBed.inject(HttpTestingController);
    fixture.componentRef.setInput('jobId', 'j1');
    fixture.componentRef.setInput('version', '2026-11-28T10:00:06Z');
    await fixture.whenStable();
  });

  afterEach(() => http.verify());

  it('load_SucceededJob_ShowsPromptResponseEvaluationAttemptsAndRisk', async () => {
    http.expectOne('http://api/jobs/j1').flush(details());
    await fixture.whenStable();

    expect(text()).toContain('Explain backoff.');
    expect(text()).toContain('Wait longer each time.');
    expect(text()).toContain('840 ms');
    expect(text()).toContain('0.82');
    expect(text()).toContain('wordCount');
    expect(text()).toContain('Failed, retry scheduled');
    expect(text()).toContain('Simulated rate limit (429).');
    expect(text()).toContain('Tries to override instructions');
  });

  it('versionChange_RefetchesAndKeepsShowingOldCopyMeanwhile', async () => {
    http.expectOne('http://api/jobs/j1').flush(details({ response: null, evaluation: null }));
    await fixture.whenStable();

    fixture.componentRef.setInput('version', '2026-11-28T10:00:07Z');
    await fixture.whenStable();

    expect(text()).toContain('Explain backoff.');
    http.expectOne('http://api/jobs/j1').flush(details());
    await fixture.whenStable();
    expect(text()).toContain('Wait longer each time.');
  });

  it('load_NotFound_ShowsGoneMessage', async () => {
    http
      .expectOne('http://api/jobs/j1')
      .flush({ status: 404, title: 'Job not found' }, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();

    expect(text()).toContain('This job no longer exists.');
  });

  it('load_Unreachable_OffersRetry', async () => {
    http.expectOne('http://api/jobs/j1').error(new ProgressEvent('error'), { status: 0 });
    await fixture.whenStable();
    expect(text()).toContain('Cannot reach the API');

    (fixture.nativeElement as HTMLElement)
      .querySelector<HTMLButtonElement>('[role=alert] button')!
      .click();
    await fixture.whenStable();

    http.expectOne('http://api/jobs/j1').flush(details());
  });
});
