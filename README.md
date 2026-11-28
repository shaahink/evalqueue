# EvalQueue

Submit a prompt for a (simulated) LLM call, have it scored by an evaluator in the background, and
watch it move through the queue live.

- **Backend:** .NET 10 Minimal API + a background worker, PostgreSQL as the queue, SignalR for live updates.
- **Frontend:** Angular 22 (standalone, zoneless, signals) + Tailwind CSS 4, one page.

> **No real LLM is called.** `provider` and `model` choose a simulator. In Development it fails
> about 10% of calls (retryable) and 2% (permanent), and a request can force failures with
> `parameters.simulate`, so retries and dead-lettering can be shown on demand.

## Quick start

Prerequisites: [.NET SDK 10](https://dotnet.microsoft.com/download), [Node.js](https://nodejs.org)
22.22+ or 24.15+ (required by Angular 22), Docker.

```sh
# 1. Database (PostgreSQL 18 on localhost:5432; user/password/db "evalqueue", local dev only)
cd backend
docker compose up -d

# 2. API + worker on http://localhost:5080 (applies migrations on startup in Development)
dotnet run --project src/EvalQueue.Api

# 3. Frontend on http://localhost:4200 (in another terminal)
cd frontend
npm install
npm start
```

Open http://localhost:4200, submit a prompt, and watch it go `Queued → Processing → Succeeded`.
Set "Simulate failures" to see `Retry scheduled` and `Failed`.

API docs while the backend runs in Development: http://localhost:5080/scalar (OpenAPI document at
`/openapi/v1.json`).

### Tests

```sh
cd backend && dotnet test     # unit + integration (integration tests start PostgreSQL via Testcontainers: Docker must be running)
cd frontend && npm test       # Vitest
```

## API

| Endpoint | Purpose |
|---|---|
| `POST /jobs` | Validate, sanitise and store a job; returns `202` + `{ jobId, status: "Queued" }` |
| `GET /jobs?status=&page=&pageSize=` | Jobs, newest first, paged (`pageSize` ≤ 100) |
| `GET /jobs/{id}` | One job: stored prompt, response, evaluation, every attempt |
| `/hubs/jobs` (SignalR) | `JobUpdated` event for every committed change to any job |
| `GET /health` | Liveness |

Errors are RFC 9457 Problem Details; validation errors are keyed by field (`prompt`,
`parameters.temperature`, ...). Full contracts: [docs/api-contracts.md](docs/api-contracts.md).
Design decisions and their reasons: [docs/decisions.md](docs/decisions.md).

## Architecture

```
 Angular (one page)                         ASP.NET Core process
 ┌───────────────────────┐   HTTP     ┌─────────────────────────────────────────────┐
 │ submit form           │──POST────▶ │ Minimal API ─▶ JobSubmissionService         │
 │ jobs list + details   │──GET─────▶ │              (validate, sanitise, store)     │
 │ JobsStore (signals)   │            │                     │ INSERT                 │
 │                       │  SignalR   │                     ▼                        │
 │ JobsRealtime  ◀───────│◀─JobUpdated│ JobsHub ◀── publish ── PostgreSQL `jobs`     │
 └───────────────────────┘            │   after commit        ▲  (the queue)         │
                                      │                       │ claim: FOR UPDATE    │
                                      │ JobWorkerService ─────┘   SKIP LOCKED        │
                                      │  └▶ JobRunner: simulated LLM → evaluator     │
                                      │       → succeed / retry with backoff / fail  │
                                      └─────────────────────────────────────────────┘
```

### Backend (`backend/`)

| Project | Role |
|---|---|
| `EvalQueue.Core` | Domain and rules, no I/O: the `Job` aggregate and its state transitions, submission validation, prompt sanitisation and injection signals, retry policy, evaluators, the simulated LLM. |
| `EvalQueue.Infrastructure` | EF Core + Npgsql persistence, the PostgreSQL queue (`PostgresJobQueue`), the background `JobWorkerService`. |
| `EvalQueue.Api` | Host: endpoints (thin: request → command → service → HTTP result), SignalR hub, configuration, CORS. |
| `EvalQueue.UnitTests`, `EvalQueue.IntegrationTests` | xUnit v3; integration tests run against real PostgreSQL (Testcontainers). |

**How a job runs**

1. `POST /jobs` validates and sanitises the request and inserts a row. Storing it is what queues
   it, so it survives restarts. The worker is woken immediately.
2. A worker claims the oldest due job in one short transaction (`SELECT ... FOR UPDATE SKIP LOCKED`),
   which sets a lease and counts the attempt. Several workers or processes never take the same job.
3. The attempt (simulated LLM call, then the evaluator) runs outside any transaction, with a
   per-attempt timeout.
4. The result is saved only if the lease is still ours (optimistic concurrency on the lease token).
   - Success → `Succeeded` with the response and the score.
   - Transient failure → back to `Queued` with exponential backoff and jitter, until `MaxAttempts` (default 3).
   - Permanent failure or attempts used up → `Failed` (dead-lettered).
5. Every committed change is pushed to SignalR clients.

A crashed worker's lease expires and the job is reclaimed (counts as an attempt). Graceful shutdown
hands in-flight jobs back without using an attempt.

### Frontend (`frontend/`)

| Path | Role |
|---|---|
| `features/jobs/jobs-page.*` | The page: submit form, live jobs list with filter and paging, expandable details. |
| `features/jobs/submit/` | `SubmitJobForm`: client checks mirroring the server, server field errors mapped to fields, transport/413/5xx messages. |
| `features/jobs/details/` | `JobDetailsPanel`: `GET /jobs/{id}`, re-fetched on every push for that job. |
| `features/jobs/data/jobs-store.ts` | One page of `GET /jobs` as signals, merged with SignalR pushes. |
| `features/jobs/data/jobs-realtime.ts` | SignalR connection: `JobUpdated` stream, connection status, reconnects forever. |
| `features/jobs/data/job-status.ts` | Pure rules: what each status means to the user, and which update wins when they arrive out of order. |
| `core/api/` | API base URL, Problem Details → `ApiError`. |

Live updates are best-effort: anything pushed while disconnected is lost, so the list is
re-fetched after every (re)connect. Updates are merged by the server's `updatedAt`, and a finished
job is never moved back, so a slow HTTP response can't undo a newer push.

## Configuration

Backend settings live in `backend/src/EvalQueue.Api/appsettings.json`, with Development overrides
in `appsettings.Development.json`.

| Section | What it controls |
|---|---|
| `ConnectionStrings:EvalQueue` | PostgreSQL connection |
| `Cors:AllowedOrigins` | Browser origins allowed to call the API and hub (Development: `http://localhost:4200`) |
| `Llm:Models` | Model allowlist per provider |
| `Submission` | Prompt and parameter size limits; `RejectSuspectedInjection` |
| `Retry` | `MaxAttempts`, `BaseDelay`, `MaxDelay` |
| `Worker` | `Concurrency`, poll interval, lease duration, per-attempt timeout |
| `Simulator` | Failure rates; `AllowRequestOverrides` enables `parameters.simulate` |

Frontend: the API URL is in `frontend/src/environments/` (`http://localhost:5080` for `ng serve`,
same origin for production builds).

## Extending

- **Add an evaluator metric.** Implement `IEvaluator` in `EvalQueue.Core/Evaluation` (a lower-case
  `Metric` name and `EvaluateAsync` returning a score in [0, 1] plus a details object), then register
  it in `ServiceRegistration` with `services.AddEvaluator<MyEvaluator>()`. The metric is accepted by
  `POST /jobs` straight away. In the frontend, add the name to `EVALUATOR_METRICS` and the
  `EvaluatorMetric` type in `job.models.ts`.
- **Add a model or provider.** Models: add the id to `Llm:Models`, and to `MODELS_BY_PROVIDER` in the
  frontend. A new provider also needs an `LlmProvider` value and a name in `LlmProviderNames`.
- **Call a real LLM.** Implement `ILlmClient` (throw `LlmCallException` with `Transient` for rate
  limits/timeouts and `Permanent` for bad requests, so retries work) and return it from an
  `ILlmClientResolver` registered in place of `SimulatedLlmClientResolver`.
- **Scale out.** The queue is already safe for several workers and processes (`SKIP LOCKED`, leases).
  To run more than one API instance, add a SignalR backplane (e.g. Redis), or move the worker to its
  own host and keep the hub in the API.
- **New job fields in the UI.** Add them to the backend response records
  (`Api/Jobs/Contracts/JobResponses.cs`), mirror them in `frontend/.../data/job.models.ts`, and show
  them in `job-details.html`. If they change live, also add them to `JobUpdatedMessage` and
  `JobState`.

Out of scope for now: authentication, idempotency keys, cancelling or re-queuing jobs.
