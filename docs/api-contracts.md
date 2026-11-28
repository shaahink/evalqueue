# EvalQueue API: Endpoints and Contracts

This is the contract between the EvalQueue backend and its clients (the Angular frontend first).
Keep it in step with the code. Integration tests pin every endpoint below, and `OpenApiDocumentTests`
pins the OpenAPI schema.

| Endpoint | Purpose | Status |
|---|---|---|
| `POST /jobs` | Submit a prompt for evaluation | **Implemented** |
| `GET /jobs` | List jobs: paged, newest first, optional status filter | **Implemented** |
| `GET /jobs/{id}` | One job with its result and attempt history | **Implemented** |
| SignalR `/hubs/jobs` | Real-time `JobUpdated` events | **Implemented** |
| `GET /health` | Liveness probe | **Implemented** |

> **The LLM is simulated.** No real OpenAI or Anthropic API is ever called. `provider` and `model`
> choose which simulator runs. Simulated latency is 0.3–1.2 s.

---

## 1. Basics

| Item | Value |
|---|---|
| Base URL (local dev) | `http://localhost:5080` |
| Start the backend | `cd backend && docker compose up -d && dotnet run --project src/EvalQueue.Api` |
| OpenAPI document | `GET /openapi/v1.json` (OpenAPI 3.1; every environment except Production) |
| Interactive docs | `http://localhost:5080/scalar` (Development only) |
| Authentication | None (out of scope for now) |
| CORS | Origins from `Cors:AllowedOrigins` (Development: `http://localhost:4200`). Methods `GET` and `POST`; credentials allowed (the SignalR client needs them); `Location` is exposed. |

**Generating a TypeScript client:**
`npx openapi-typescript http://localhost:5080/openapi/v1.json -o src/app/api/schema.d.ts`.
The hand-written interfaces in section 7 match it. The SignalR event isn't in OpenAPI; its shape is in section 5.

**Angular dev proxy (an alternative to CORS):**
`{ "/jobs": { "target": "http://localhost:5080" }, "/hubs": { "target": "http://localhost:5080", "ws": true } }`.

### Conventions

- **JSON** request and response bodies; property names are `camelCase`.
- **Ids** are UUID v7 strings. They sort by creation time.
- **Timestamps** are ISO 8601 in UTC (`"2026-11-28T16:06:07.699842+00:00"`).
- **Enums** are strings. Status, outcome and failure-kind values are PascalCase (`"Queued"`). Provider names are lower-case (`"openai"`).
- **Errors** are [RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457) (`application/problem+json`). Validation failures add `errors: { field: [messages] }`.

---

## 2. `POST /jobs`: submit a job

Validates and sanitises the request and stores the job in PostgreSQL. Storing it is what queues
it, so it survives restarts. The response comes back straight away. A background worker
then processes the job.

### Request

`Content-Type: application/json`. Body: at most 256 KB.

```json
{
  "prompt": "Explain exponential backoff in two sentences.",
  "provider": "openai",
  "model": "gpt-5",
  "evaluatorMetric": "conciseness",
  "parameters": { "temperature": 0.2, "max_tokens": 200 }
}
```

| Field | Type | Required | Rules |
|---|---|---|---|
| `prompt` | string | yes | Not blank. At most **32,000 characters** (code points), counted **after** sanitisation. No unpaired surrogates. |
| `provider` | string | yes | `"openai"` or `"anthropic"`. Case-insensitive. |
| `model` | string | yes | Must be on the provider's allowlist (below). **Case-sensitive.** |
| `evaluatorMetric` | string | yes | `"conciseness"` or `"relevance"`. Case-insensitive; stored in lower case. |
| `parameters` | object | no | A JSON object, at most 16 KB. Omitted or `null` is stored as `{}`. Known keys are checked (below); other keys are stored as given. |

| Provider | Models |
|---|---|
| `openai` | `gpt-5`, `gpt-5-mini` |
| `anthropic` | `claude-opus-5-5`, `claude-sonnet-5-5`, `claude-haiku-5-5` |

| Parameter | Rule | Effect in the simulator |
|---|---|---|
| `temperature` | number, 0 to 2 | Higher means a longer response (1 to 5 sentences) |
| `top_p` | number, 0 to 1 | (stored) |
| `max_tokens` | whole number ≥ 1 | Truncates the response to about `4 × max_tokens` characters |
| `simulate` | object (below) | Forces failures. **Development only**: ignored elsewhere, but its shape is always validated |

**`parameters.simulate`** lets you demonstrate retries, backoff and dead-lettering on demand:

```json
"simulate": { "failTimes": 2, "failureKind": "transient" }
```

| Key | Default | Rule |
|---|---|---|
| `failTimes` | 1 | Whole number 0 to 10: the first N attempts fail |
| `failureKind` | `"transient"` | `"transient"` (retried with backoff), `"permanent"` (dead-lettered straight away) or `"timeout"` (the call hangs until the per-attempt timeout, then counts as transient) |

Unknown keys inside `simulate` are rejected, which catches typos. When `simulate` is present, the
random failure rates are switched off for that job. Without `simulate`, Development has random
failures: 10% transient and 2% permanent.

**Prompt sanitisation.** The stored prompt can differ from the one sent, so show the version from
`GET /jobs/{id}`.
- Outer whitespace is trimmed and line endings become `\n`.
- Removed: control characters, zero-width characters, bidi override characters, Unicode tag
  characters, runs of joiners, and stacked variation selectors.
- Single ZWJ/ZWNJ are kept (Persian, Arabic, Indic scripts and emoji need them).
- Text is normalised to NFC.

**Prompt-injection signals.** Common injection phrasing (`instruction_override`, `role_marker_spoofing`,
`system_prompt_extraction`) is recorded in `promptRiskSignals`, and the job is still accepted.
With `Submission:RejectSuspectedInjection = true` such prompts get a 400 instead.

### Responses

**202 Accepted.** Header `Location: /jobs/{jobId}`.

```json
{ "jobId": "01a222e8-2053-7221-bda6-9ae3c4b7d0bd", "status": "Queued" }
```

**400 Bad Request.** Every invalid field is reported at once. Possible error keys: `prompt`, `provider`, `model`,
`evaluatorMetric`, `parameters`, `parameters.temperature`, `parameters.top_p`, `parameters.max_tokens`,
`parameters.simulate`. The keys are stable; show the messages as they are.

```json
{
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "prompt": ["Prompt is required."],
    "provider": ["Unknown provider 'google'. Supported: openai, anthropic."]
  }
}
```

| Status | When |
|---|---|
| 400 | Body isn't valid JSON, or a field has the wrong JSON type (Problem Details without `errors`) |
| 413 | Body over 256 KB |
| 415 | `Content-Type` isn't `application/json` |

---

## 3. `GET /jobs`: list jobs (paginated)

| Query | Type | Default | Rules |
|---|---|---|---|
| `status` | string | (all) | `Queued`, `Processing`, `Succeeded`, `Failed` (case-insensitive) |
| `page` | integer | 1 | ≥ 1. A page past the end returns `items: []` |
| `pageSize` | integer | 20 | 1 to 100 |

Ordered newest first (`createdAt`, then `id`, descending).

**200 OK**

```json
{
  "items": [
    {
      "id": "01a22308-2ec6-717e-8e15-fa8a48542970",
      "status": "Succeeded",
      "provider": "anthropic",
      "model": "claude-sonnet-5-5",
      "evaluatorMetric": "conciseness",
      "attemptCount": 3,
      "maxAttempts": 3,
      "score": 1,
      "createdAt": "2026-11-28T17:01:02.118000+00:00",
      "updatedAt": "2026-11-28T17:01:05.902000+00:00",
      "completedAt": "2026-11-28T17:01:05.902000+00:00"
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1,
  "totalPages": 1
}
```

`score` is `null` until the job succeeds. `totalPages` is 0 when there are no jobs.
**400** (Problem Details, `errors` keyed `status`, `page` or `pageSize`) for invalid query values.

---

## 4. `GET /jobs/{id}`: job details

**200 OK.** All the list-item fields, plus:

```json
{
  "prompt": "What is a dead-letter queue?",
  "parameters": { "simulate": { "failTimes": 2, "failureKind": "transient" } },
  "promptRiskSignals": [],
  "nextAttemptAt": "2026-11-28T17:01:04.770000+00:00",
  "lastError": null,
  "response": {
    "text": "[simulated claude-sonnet-5-5] Happy to help with that. This covers dead, letter, queue. ...",
    "promptTokens": 7,
    "completionTokens": 41,
    "latencyMs": 812
  },
  "evaluation": {
    "metric": "conciseness",
    "score": 1,
    "details": { "wordCount": 30, "targetWords": 60 }
  },
  "attempts": [
    { "attemptNumber": 1, "startedAt": "...", "finishedAt": "...", "outcome": "RetryScheduled",
      "failureKind": "Transient", "error": "Simulated transient failure forced by parameters.simulate (attempt 1 of the first 2).",
      "retryAt": "..." },
    { "attemptNumber": 2, "startedAt": "...", "finishedAt": "...", "outcome": "RetryScheduled",
      "failureKind": "Transient", "error": "...", "retryAt": "..." },
    { "attemptNumber": 3, "startedAt": "...", "finishedAt": "...", "outcome": "Succeeded",
      "failureKind": null, "error": null, "retryAt": null }
  ]
}
```

- `response` and `evaluation` are `null` until the job succeeds.
- `lastError` holds the latest failure; it is cleared on success and always set when `Failed`.
- `attempts` are oldest first. `retryAt` is when the job became claimable again after that attempt.
- **Evaluation details** are provisional heuristics, to be replaced when the real evaluation requirements are settled:
  - `conciseness`: `{ wordCount, targetWords }`. The score is 1 at or under 60 words, then `60 / words`.
  - `relevance`: `{ matchedTerms, promptTerms, missingTerms[] }`. The score is the fraction of the prompt's content words that appear in the response.

**404 Not Found** (Problem Details) for an unknown id. A non-GUID id doesn't match the route, so it's also a 404.

---

## 5. Real-time updates: SignalR hub `/hubs/jobs`

Every **committed** transition is pushed to every connected client as the `JobUpdated` event:
- submitted (`Queued`)
- claimed (`Processing`)
- retry scheduled (`Queued` with a later `nextAttemptAt`)
- `Succeeded`
- dead-lettered (`Failed`)
- crash-recovered (`Queued` or `Failed`)

Filter by `jobId` on the client.

```ts
import * as signalR from '@microsoft/signalr';

const hub = new signalR.HubConnectionBuilder()
  .withUrl('http://localhost:5080/hubs/jobs')
  .withAutomaticReconnect()
  .build();

hub.on('JobUpdated', (u: JobUpdatedMessage) => { /* patch the job in your store */ });
hub.onreconnected(() => { /* re-fetch GET /jobs: events sent while disconnected are not replayed */ });
await hub.start();
```

```json
{
  "jobId": "01a22308-2ec6-717e-8e15-fa8a48542970",
  "status": "Queued",
  "attemptCount": 1,
  "maxAttempts": 3,
  "nextAttemptAt": "2026-11-28T17:01:03.410000+00:00",
  "lastError": "Simulated transient failure forced by parameters.simulate (attempt 1 of the first 2).",
  "score": null,
  "updatedAt": "2026-11-28T17:01:02.950000+00:00",
  "completedAt": null
}
```

A job that fails once and then succeeds emits, in order: `Queued(0)`, `Processing(1)`,
`Queued(1)`, `Processing(2)`, `Succeeded(2)`. The number in brackets is `attemptCount`.
Delivery is best-effort (in-process, single API instance). `GET /jobs/{id}` is always the source of truth.

---

## 6. Job lifecycle and failure handling

```
            submit
              |
              v
   +----> [Queued] --claim--> [Processing] --success--> [Succeeded]
   |        ^                      |
   |        |  release (shutdown)  |-- transient failure, attempts left: back off, retry
   |        +----------------------+
   |                               |-- permanent failure, or attempts used up (default 3)
   |                               +--------------------------------------> [Failed]
   +--- lease expired (worker crashed): counts as a transient failure
```

| Status | Terminal | Meaning |
|---|---|---|
| `Queued` | no | Waiting. After a failure, `nextAttemptAt` is in the future (backoff). |
| `Processing` | no | Claimed by a worker under a lease (default 60 s; each attempt has a 30 s timeout). |
| `Succeeded` | yes | `response` and `evaluation` are set. |
| `Failed` | yes | Dead-lettered: see `lastError` and `attempts`. |

- **Backoff:** `random[0,1) × min(2 s × 2^(attempt−1), 60 s)`, i.e. full jitter.
- **Attempt outcomes:**
  - `InProgress`
  - `Succeeded`
  - `RetryScheduled`
  - `DeadLettered`
  - `LeaseExpired`: the worker crashed; the job is retried or dead-lettered.
  - `Released`: graceful shutdown; the attempt is given back, so the next attempt reuses its number.
- **Crash safety:**
  - A claim is committed before work starts.
  - A result is saved only if the worker still holds the lease.
  - If a worker dies, its lease expires and the job is recovered, both at startup and every 15 s.
  - Processing is at-least-once: a simulated call can run twice if the process dies after the call but before the save.

---

## 7. TypeScript interfaces

```ts
export type JobStatus = 'Queued' | 'Processing' | 'Succeeded' | 'Failed';
export type LlmProvider = 'openai' | 'anthropic';
export type EvaluatorMetric = 'conciseness' | 'relevance';
export type PromptRiskSignal = 'instruction_override' | 'role_marker_spoofing' | 'system_prompt_extraction';
export type AttemptOutcome = 'InProgress' | 'Succeeded' | 'RetryScheduled' | 'DeadLettered' | 'LeaseExpired' | 'Released';
export type FailureKind = 'Transient' | 'Permanent';

export interface SubmitJobRequest {
  prompt: string;
  provider: LlmProvider;
  model: string;
  evaluatorMetric: EvaluatorMetric;
  parameters?: Record<string, unknown> | null; // may include simulate (Development)
}

export interface SubmitJobResponse { jobId: string; status: JobStatus; }

export interface ProblemDetails {
  type?: string; title?: string; status?: number; detail?: string; traceId?: string;
  errors?: Record<string, string[]>;
}

export interface JobSummary {
  id: string;
  status: JobStatus;
  provider: LlmProvider;
  model: string;
  evaluatorMetric: EvaluatorMetric;
  attemptCount: number;
  maxAttempts: number;
  score: number | null;
  createdAt: string;
  updatedAt: string;
  completedAt: string | null;
}

export interface PagedResponse<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export interface JobAttempt {
  attemptNumber: number;
  startedAt: string;
  finishedAt: string | null;
  outcome: AttemptOutcome;
  failureKind: FailureKind | null;
  error: string | null;
  retryAt: string | null;
}

export interface JobDetails extends JobSummary {
  prompt: string;
  parameters: Record<string, unknown>;
  promptRiskSignals: PromptRiskSignal[];
  nextAttemptAt: string;
  lastError: string | null;
  response: { text: string; promptTokens: number; completionTokens: number; latencyMs: number } | null;
  evaluation: { metric: EvaluatorMetric; score: number; details: Record<string, unknown> } | null;
  attempts: JobAttempt[];
}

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
```

---

## 8. Changelog

| Date | Change |
|---|---|
| 2026-11-28 | `POST /jobs` implemented. |
| 2026-11-28 | Worker implemented. `GET /jobs` (now with `totalPages` and `score`) and `GET /jobs/{id}` (attempts now include `retryAt`) implemented. SignalR `/hubs/jobs` added. `parameters.simulate` added. |
