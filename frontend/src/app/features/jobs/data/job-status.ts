import { JobDetails, JobStatus, JobSummary, JobUpdatedMessage } from './job.models';

/**
 * What the UI knows about a job's queue state. Every source (the 202 from POST /jobs,
 * GET /jobs, GET /jobs/{id}, a SignalR "JobUpdated" push) is turned into this shape and merged
 * with mergeJobState.
 */
export interface JobState {
  status: JobStatus;
  /** Attempts started so far. 0 until a worker first claims the job. */
  attemptCount: number;
  maxAttempts: number | null;
  /** null when the source does not carry it (GET /jobs list items, the 202). */
  nextAttemptAt: string | null;
  lastError: string | null;
  score: number | null;
  /** Server time of this state. null for the 202 response, which carries no timestamp. */
  updatedAt: string | null;
}

export type StatusTone = 'neutral' | 'info' | 'warning' | 'success' | 'danger';

export interface StatusView {
  label: string;
  tone: StatusTone;
  terminal: boolean;
  /** "2 of 3" once a worker has claimed the job. */
  attempt: string | null;
  /** Set while a retry is waiting for its backoff to elapse. */
  retryAt: string | null;
  error: string | null;
}

export function isTerminal(status: JobStatus): boolean {
  return status === 'Succeeded' || status === 'Failed';
}

/** The state implied by the 202 response to POST /jobs. */
export function submittedState(status: JobStatus): JobState {
  return {
    status,
    attemptCount: 0,
    maxAttempts: null,
    nextAttemptAt: null,
    lastError: null,
    score: null,
    updatedAt: null,
  };
}

/** State from GET /jobs (summary: no retry time or error) or GET /jobs/{id} (details). */
export function stateFromJob(job: JobSummary | JobDetails): JobState {
  return {
    status: job.status,
    attemptCount: job.attemptCount,
    maxAttempts: job.maxAttempts,
    nextAttemptAt: 'nextAttemptAt' in job ? job.nextAttemptAt : null,
    lastError: 'lastError' in job ? job.lastError : null,
    score: job.score,
    updatedAt: job.updatedAt,
  };
}

/** State from a SignalR "JobUpdated" message. */
export function stateFromUpdate(message: JobUpdatedMessage): JobState {
  return {
    status: message.status,
    attemptCount: message.attemptCount,
    maxAttempts: message.maxAttempts,
    nextAttemptAt: message.nextAttemptAt,
    lastError: message.lastError,
    score: message.score,
    updatedAt: message.updatedAt,
  };
}

/**
 * Turns the backend status into what the user should see. The backend has four statuses, but
 * "Queued" means two different things: waiting for the first attempt, or waiting to retry after a
 * failed one (decision C2: a retry goes back to Queued with a future nextAttemptAt).
 */
export function projectStatus(state: JobState): StatusView {
  const attempt =
    state.attemptCount > 0
      ? state.maxAttempts
        ? `${state.attemptCount} of ${state.maxAttempts}`
        : `${state.attemptCount}`
      : null;
  const base = { attempt, retryAt: null, error: null };

  switch (state.status) {
    case 'Queued':
      return state.attemptCount > 0
        ? {
            ...base,
            label: 'Retry scheduled',
            tone: 'warning',
            terminal: false,
            retryAt: state.nextAttemptAt,
            error: state.lastError,
          }
        : { ...base, label: 'Queued', tone: 'neutral', terminal: false };
    case 'Processing':
      return { ...base, label: 'Processing', tone: 'info', terminal: false };
    case 'Succeeded':
      return { ...base, label: 'Succeeded', tone: 'success', terminal: true };
    case 'Failed':
      return { ...base, label: 'Failed', tone: 'danger', terminal: true, error: state.lastError };
    default:
      // A status added on the backend that this build does not know yet: show it as-is.
      return { ...base, label: String(state.status), tone: 'neutral', terminal: false };
  }
}

/**
 * Keeps the newest state when updates arrive out of order (a slow GET finishing after a push, or a
 * push arriving before the 202):
 * - a terminal state is final (the backend has no re-queue, decision D9);
 * - an update without a server timestamp (the 202) never overrides one with a timestamp;
 * - otherwise a strictly later updatedAt wins (an equal one is the same server state, and the
 *   current copy may carry more fields, e.g. a push's lastError vs a list item's null).
 */
export function mergeJobState(current: JobState | undefined, incoming: JobState): JobState {
  if (!current) {
    return incoming;
  }
  if (isTerminal(current.status)) {
    return current;
  }
  if (incoming.updatedAt === null) {
    return current.updatedAt === null ? incoming : current;
  }
  if (current.updatedAt !== null && compareTimestamps(incoming.updatedAt, current.updatedAt) <= 0) {
    return current;
  }
  return incoming;
}

/**
 * Compares ISO 8601 timestamps at full precision. The API sends microseconds
 * ("...:07.699842+00:00"), which Date.parse truncates to milliseconds.
 */
export function compareTimestamps(a: string, b: string): number {
  const split = (value: string) => {
    const fraction = /\.(\d+)/.exec(value)?.[1] ?? '';
    return {
      seconds: Date.parse(value.replace(/\.\d+/, '')),
      fraction: fraction.padEnd(9, '0').slice(0, 9),
    };
  };
  const x = split(a);
  const y = split(b);
  if (x.seconds !== y.seconds) {
    return x.seconds < y.seconds ? -1 : 1;
  }
  return x.fraction === y.fraction ? 0 : x.fraction < y.fraction ? -1 : 1;
}
