/**
 * Wire types for the EvalQueue API. They mirror the backend records in
 * backend/src/EvalQueue.Api/Jobs/Contracts (JobResponses.cs, SubmitJob*.cs) and
 * backend/src/EvalQueue.Api/Realtime/JobsHub.cs. docs/api-contracts.md describes the same API.
 */

export type JobStatus = 'Queued' | 'Processing' | 'Succeeded' | 'Failed';
export type LlmProvider = 'openai' | 'anthropic';
export type EvaluatorMetric = 'conciseness' | 'relevance';
export type PromptRiskSignal =
  'instruction_override' | 'role_marker_spoofing' | 'system_prompt_extraction';
export type AttemptOutcome =
  'InProgress' | 'Succeeded' | 'RetryScheduled' | 'DeadLettered' | 'LeaseExpired' | 'Released';
export type FailureKind = 'Transient' | 'Permanent';

export const JOB_STATUSES: readonly JobStatus[] = ['Queued', 'Processing', 'Succeeded', 'Failed'];

/** Mirrors Llm:Models in backend appsettings.json; the API does not expose the allowlist. */
export const MODELS_BY_PROVIDER: Record<LlmProvider, readonly string[]> = {
  openai: ['gpt-5', 'gpt-5-mini'],
  anthropic: ['claude-opus-5-5', 'claude-sonnet-5-5', 'claude-haiku-5-5'],
};

/** Mirrors the evaluators registered in the backend (AddEvaluator<...>). */
export const EVALUATOR_METRICS: readonly EvaluatorMetric[] = ['conciseness', 'relevance'];

// ---------- POST /jobs ----------

export interface SubmitJobRequest {
  prompt: string;
  provider: LlmProvider;
  /** Case-sensitive; must be on the provider's allowlist. */
  model: string;
  evaluatorMetric: EvaluatorMetric;
  /** Known keys are validated: temperature (0-2), top_p (0-1), max_tokens (positive int). */
  parameters?: Record<string, unknown> | null;
}

/** 202 Accepted body. The Location header points at /jobs/{jobId}. */
export interface SubmitJobResponse {
  jobId: string;
  /** Always 'Queued'. */
  status: JobStatus;
}

// ---------- GET /jobs ----------

export interface JobSummary {
  id: string;
  status: JobStatus;
  provider: LlmProvider;
  model: string;
  evaluatorMetric: EvaluatorMetric;
  attemptCount: number;
  maxAttempts: number;
  /** Evaluation score in [0, 1]; null until the job succeeds. */
  score: number | null;
  createdAt: string;
  updatedAt: string;
  completedAt: string | null;
}

export interface JobListQuery {
  /** 1-based; server default 1. */
  page?: number;
  /** 1-100; server default 20. */
  pageSize?: number;
  /** Case-insensitive on the server. */
  status?: JobStatus;
}

export interface PagedResponse<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

// ---------- GET /jobs/{id} ----------

export interface JobAttempt {
  attemptNumber: number;
  startedAt: string;
  finishedAt: string | null;
  outcome: AttemptOutcome;
  failureKind: FailureKind | null;
  error: string | null;
  /** When the retry after this attempt was scheduled for (RetryScheduled only). */
  retryAt: string | null;
}

export interface LlmResponse {
  text: string;
  promptTokens: number;
  completionTokens: number;
  latencyMs: number;
}

export interface Evaluation {
  metric: EvaluatorMetric;
  score: number;
  /** Evaluator-specific, e.g. { wordCount, targetWords } or { matchedTerms, promptTerms, missingTerms }. */
  details: Record<string, unknown>;
}

export interface JobDetails extends JobSummary {
  /** The stored prompt, after sanitisation: may differ from what was submitted. */
  prompt: string;
  parameters: Record<string, unknown>;
  promptRiskSignals: PromptRiskSignal[];
  /** Always set: equals createdAt until a retry pushes it out. */
  nextAttemptAt: string;
  lastError: string | null;
  response: LlmResponse | null;
  evaluation: Evaluation | null;
  /** Oldest first. */
  attempts: JobAttempt[];
}

// ---------- SignalR hub /hubs/jobs ----------

export const JOBS_HUB_PATH = '/hubs/jobs';
export const JOB_UPDATED_EVENT = 'JobUpdated';

/** Payload of "JobUpdated": sent to every client for every committed transition of any job. */
export interface JobUpdatedMessage {
  jobId: string;
  status: JobStatus;
  attemptCount: number;
  maxAttempts: number;
  nextAttemptAt: string;
  lastError: string | null;
  score: number | null;
  updatedAt: string;
  completedAt: string | null;
}
