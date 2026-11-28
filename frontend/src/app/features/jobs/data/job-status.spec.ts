import {
  JobState,
  compareTimestamps,
  mergeJobState,
  projectStatus,
  stateFromJob,
  stateFromUpdate,
  submittedState,
} from './job-status';
import { JobDetails, JobSummary } from './job.models';

const state = (overrides: Partial<JobState>): JobState => ({
  status: 'Queued',
  attemptCount: 0,
  maxAttempts: 3,
  nextAttemptAt: null,
  lastError: null,
  score: null,
  updatedAt: '2026-11-28T10:00:00Z',
  ...overrides,
});

describe('projectStatus', () => {
  it('projectStatus_QueuedBeforeFirstAttempt_ShowsQueued', () => {
    const view = projectStatus(state({ status: 'Queued', attemptCount: 0 }));

    expect(view).toMatchObject({
      label: 'Queued',
      tone: 'neutral',
      terminal: false,
      attempt: null,
    });
  });

  it('projectStatus_QueuedAfterFailedAttempt_ShowsRetryScheduled', () => {
    const view = projectStatus(
      state({
        status: 'Queued',
        attemptCount: 1,
        nextAttemptAt: '2026-11-28T10:00:04Z',
        lastError: 'Rate limited',
      }),
    );

    expect(view).toMatchObject({
      label: 'Retry scheduled',
      tone: 'warning',
      terminal: false,
      attempt: '1 of 3',
      retryAt: '2026-11-28T10:00:04Z',
      error: 'Rate limited',
    });
  });

  it('projectStatus_Processing_ShowsAttempt', () => {
    const view = projectStatus(state({ status: 'Processing', attemptCount: 2 }));

    expect(view).toMatchObject({ label: 'Processing', tone: 'info', attempt: '2 of 3' });
  });

  it('projectStatus_Succeeded_IsTerminal', () => {
    expect(projectStatus(state({ status: 'Succeeded', attemptCount: 1 }))).toMatchObject({
      label: 'Succeeded',
      tone: 'success',
      terminal: true,
    });
  });

  it('projectStatus_Failed_IsTerminalWithError', () => {
    const view = projectStatus(state({ status: 'Failed', attemptCount: 3, lastError: 'Timeout' }));

    expect(view).toMatchObject({
      label: 'Failed',
      tone: 'danger',
      terminal: true,
      error: 'Timeout',
    });
  });

  it('projectStatus_UnknownStatus_ShowsRawValue', () => {
    const view = projectStatus(state({ status: 'Cancelled' as never }));

    expect(view).toMatchObject({ label: 'Cancelled', tone: 'neutral', terminal: false });
  });

  it('projectStatus_SubmitResponse_ShowsQueued', () => {
    expect(projectStatus(submittedState('Queued')).label).toBe('Queued');
  });
});

describe('mergeJobState', () => {
  it('mergeJobState_NoCurrent_TakesIncoming', () => {
    const incoming = state({});

    expect(mergeJobState(undefined, incoming)).toBe(incoming);
  });

  it('mergeJobState_NewerUpdate_TakesIncoming', () => {
    const current = state({ status: 'Processing', updatedAt: '2026-11-28T10:00:01Z' });
    const incoming = state({
      status: 'Queued',
      attemptCount: 1,
      updatedAt: '2026-11-28T10:00:02Z',
    });

    expect(mergeJobState(current, incoming)).toBe(incoming);
  });

  it('mergeJobState_OlderUpdate_KeepsCurrent', () => {
    const current = state({ status: 'Processing', updatedAt: '2026-11-28T10:00:02Z' });
    const incoming = state({ status: 'Queued', updatedAt: '2026-11-28T10:00:01Z' });

    expect(mergeJobState(current, incoming)).toBe(current);
  });

  it('mergeJobState_CurrentTerminal_KeepsCurrent', () => {
    const current = state({ status: 'Succeeded', updatedAt: '2026-11-28T10:00:01Z' });
    const incoming = state({ status: 'Processing', updatedAt: '2026-11-28T10:00:09Z' });

    expect(mergeJobState(current, incoming)).toBe(current);
  });

  it('mergeJobState_SubmitResponseAfterPush_KeepsPush', () => {
    const current = state({ status: 'Processing', updatedAt: '2026-11-28T10:00:01Z' });

    expect(mergeJobState(current, submittedState('Queued'))).toBe(current);
  });

  it('mergeJobState_NewerByMicroseconds_TakesIncoming', () => {
    const current = state({ status: 'Processing', updatedAt: '2026-11-28T16:06:07.699842+00:00' });
    const incoming = state({ status: 'Succeeded', updatedAt: '2026-11-28T16:06:07.699901+00:00' });

    expect(mergeJobState(current, incoming)).toBe(incoming);
  });

  it('mergeJobState_SameUpdatedAt_KeepsCurrent', () => {
    const current = state({ status: 'Queued', attemptCount: 1, lastError: 'Rate limited' });
    const incoming = state({ status: 'Queued', attemptCount: 1, lastError: null });

    expect(mergeJobState(current, incoming)).toBe(current);
  });
});

describe('stateFromJob', () => {
  const summary: JobSummary = {
    id: 'j1',
    status: 'Queued',
    provider: 'openai',
    model: 'gpt-5',
    evaluatorMetric: 'conciseness',
    attemptCount: 1,
    maxAttempts: 3,
    score: null,
    createdAt: '2026-11-28T10:00:00Z',
    updatedAt: '2026-11-28T10:00:02Z',
    completedAt: null,
  };

  it('stateFromJob_Summary_HasNoRetryTimeOrError', () => {
    expect(stateFromJob(summary)).toEqual({
      status: 'Queued',
      attemptCount: 1,
      maxAttempts: 3,
      nextAttemptAt: null,
      lastError: null,
      score: null,
      updatedAt: '2026-11-28T10:00:02Z',
    });
  });

  it('stateFromJob_DetailsDuringBackoff_ProjectsRetryScheduled', () => {
    const details = {
      ...summary,
      nextAttemptAt: '2026-11-28T10:00:04Z',
      lastError: 'Simulated rate limit (429).',
    } as JobDetails;

    expect(projectStatus(stateFromJob(details))).toMatchObject({
      label: 'Retry scheduled',
      attempt: '1 of 3',
      retryAt: '2026-11-28T10:00:04Z',
      error: 'Simulated rate limit (429).',
    });
  });
});

describe('stateFromUpdate', () => {
  it('stateFromUpdate_Message_CarriesRetryTimeErrorAndScore', () => {
    expect(
      stateFromUpdate({
        jobId: 'j1',
        status: 'Succeeded',
        attemptCount: 2,
        maxAttempts: 3,
        nextAttemptAt: '2026-11-28T10:00:04Z',
        lastError: null,
        score: 0.82,
        updatedAt: '2026-11-28T10:00:06Z',
        completedAt: '2026-11-28T10:00:06Z',
      }),
    ).toEqual({
      status: 'Succeeded',
      attemptCount: 2,
      maxAttempts: 3,
      nextAttemptAt: '2026-11-28T10:00:04Z',
      lastError: null,
      score: 0.82,
      updatedAt: '2026-11-28T10:00:06Z',
    });
  });
});

describe('compareTimestamps', () => {
  it.each([
    ['2026-11-28T10:00:00.000001+00:00', '2026-11-28T10:00:00.000002+00:00', -1],
    ['2026-11-28T10:00:00.5+00:00', '2026-11-28T10:00:00.500000+00:00', 0],
    ['2026-11-28T10:00:01+00:00', '2026-11-28T10:00:00.999999+00:00', 1],
    ['2026-11-28T11:00:00+01:00', '2026-11-28T10:00:00Z', 0],
  ])('compareTimestamps_%s_vs_%s_Is%i', (a, b, expected) => {
    expect(compareTimestamps(a, b)).toBe(expected);
  });
});
