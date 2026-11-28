# EvalQueue — Decision Log

Status: **Accepted** = locked, **Open** = still to be decided.

## Technology (Accepted)
| ID | Decision |
|----|----------|
| A1 | .NET 10 (LTS), SDK pinned via `backend/global.json` (`10.0.100`, roll forward to latest feature band). |
| A2 | PostgreSQL (`docker-compose.yml`, `postgres:18-alpine`). |
| A3 | EF Core + Npgsql for schema/migrations/reads; raw SQL with `FOR UPDATE SKIP LOCKED` for dequeue. |
| A4 | Queue is our own (the database table is the queue) — no Hangfire/Wolverine/MassTransit. |
| A5 | Minimal APIs with route groups and `TypedResults`. |
| A6 | Our own request validation (no framework); errors returned as ProblemDetails. |
| A7 | Built-in OpenAPI + Scalar UI (Development only, `/scalar`). |
| A8 | Built-in `ILogger`. |
| A9 | `TimeProvider` injected everywhere; `FakeTimeProvider` in tests. |
| A10 | Guid v7 identifiers. |
| A11 | xUnit v3 on Microsoft.Testing.Platform, Shouldly, NSubstitute (prefer fakes), Testcontainers.PostgreSql, WebApplicationFactory. |
| A12 | Avoided: MediatR, AutoMapper, FluentAssertions v8+, Moq, Polly for job retries (retries live in the queue). |

## Organisation (Accepted)
| ID | Decision |
|----|----------|
| B1 | Repo layout: `backend/` now, `frontend/` (Angular) later; `docs/` at root. |
| B2 | Projects: `EvalQueue.Core` (pure domain, no I/O), `EvalQueue.Infrastructure` (EF Core, queue, simulated LLM), `EvalQueue.Api` (host: endpoints + worker), `EvalQueue.UnitTests`, `EvalQueue.IntegrationTests`. |
| B3 | Worker runs in the API process for now; can move to its own host later. |
| B4 | `Directory.Build.props` (nullable, warnings as errors, latest-recommended analyzers, code style in build), central package versions in `Directory.Packages.props`, `.editorconfig`, `dotnet format` must pass. |
| B5 | Records for DTOs; **separate request/response models from entities**; manual mapping; feature folders. |
| B6 | Test names `Method_Scenario_ExpectedResult`, Arrange/Act/Assert. |

## Queue & worker (Accepted)
| ID | Decision |
|----|----------|
| C1 | `jobs` table holds the request and queue state; `job_attempts` holds per-attempt history. |
| C2 | Statuses: `Queued`, `Processing`, `Succeeded`, `Failed` (dead-lettered). A retry goes back to `Queued` with a future `next_attempt_at`. |
| C3 | Claim: one statement with `FOR UPDATE SKIP LOCKED`, sets lease and increments attempt count. |
| C4 | Lease (visibility timeout); an expired lease is reclaimable and counts as an attempt. |
| C5 | Writes after processing are guarded by `lease_owner`. |
| C6 | Graceful shutdown releases in-flight jobs without consuming an attempt. |
| C7 | Polling plus an in-process wake-up signal on submit. |
| C8 | Configurable worker concurrency (default 4). |
| C9 | Exponential backoff with full jitter: `min(base * 2^(attempt-1), max)`; defaults MaxAttempts=3, Base=2s, Max=60s. |
| C10 | Per-attempt timeout (default 30s), treated as a temporary (retryable) failure. |

## Submission (Accepted, 2026-11-28)
| ID | Decision |
|----|----------|
| S1 | **The LLM is simulated only.** No real provider API is called at any point. |
| S2 | Endpoints are thin (request -> command -> service -> HTTP result). Rules live in Core services: `JobSubmissionService`, `SubmitJobValidator`, `PromptSanitizer`, `PromptRiskDetector`. Separate request/response contracts in `Api/Jobs/Contracts`. |
| S3 | Prompt limit: 32,000 Unicode code points, measured **after** sanitisation. |
| S4 | Prompt-injection defence in three layers: (1) sanitise invisible/control/bidi/tag characters (single ZWJ/ZWNJ kept for Persian, Arabic, Indic scripts and emoji); (2) heuristic detection on a folded copy (NFKC, lower case, no format characters), **recorded on the job, not rejected**, with `Submission:RejectSuspectedInjection` to reject instead; (3) isolate untrusted text wherever it reaches an LLM (evaluator phase). |
| S5 | Provider names in the API are lower-case (`openai`, `anthropic`), case-insensitive on input; numeric strings rejected. Model ids are case-sensitive and must be on the per-provider allowlist in `Llm:Models`. |
| S6 | Parameters: optional JSON object, at most 16 KB; `temperature` 0-2, `top_p` 0-1, `max_tokens` positive int32 are checked; other keys pass through; stored as `jsonb`. |
| S7 | Evaluator metrics for now: `conciseness`, `relevance` (behind `IEvaluatorCatalog`; the evaluator registry replaces the fixed list). |
| S8 | `MaxAttempts` is copied onto each job at submit. |
| S9 | `POST /jobs` returns 202 + `Location: /jobs/{id}` + `{ jobId, status }`; validation errors are 400 ValidationProblem keyed by field (`parameters.<key>` for parameters); body limit 256 KB (413). |
| S10 | Job status values are PascalCase strings in JSON (`"Queued"`). |
| S11 | CORS origins come from configuration (Development: `http://localhost:4200`); `Location` is exposed. |
| S12 | The OpenAPI document (`/openapi/v1.json`) is served in every environment except Production and is part of the contract (pinned by `OpenApiDocumentTests`). Scalar UI is Development only. |
| S13 | Migrations: generated with the pinned local `dotnet-ef` tool; applied at startup only when `Database:MigrateOnStartup` is true (Development, tests). Production should use a migration bundle. |

## Worker (Accepted, 2026-11-28)
| ID | Decision |
|----|----------|
| W1 | State changes only through `Job` methods (`Claim`, `Succeed`, `Fail`, `Release`, `ExpireLease`); each validates before mutating and requires the claim's lease token. |
| W2 | Claim = raw SQL `SELECT id ... FOR UPDATE SKIP LOCKED` + `Job.Claim` + commit, in one short transaction. Processing happens outside any transaction. |
| W3 | Lease guard = `lease_token` as an EF optimistic-concurrency token; a stale worker's save writes nothing (`RunOutcome.LeaseLost`). |
| W4 | `LeaseDuration` (60 s) > `AttemptTimeout` (30 s), so no lease renewal is needed; only a dead worker lets a lease expire. Recovery runs at startup and every 15 s; an expired lease counts as a transient failure. |
| W5 | Failure classification: LLM errors carry their kind; attempt timeout and unexpected exceptions are Transient; unknown metric and evaluator exceptions are Permanent (D5). |
| W6 | Graceful shutdown releases in-flight jobs (attempt given back); results are saved with `CancellationToken.None`. |
| W7 | Simulated failures: config rates (Development 10% transient / 2% permanent) plus `parameters.simulate` (Development only; shape always validated) (D6). |
| W8 | Evaluators: `IEvaluator` + `services.AddEvaluator<T>()`; `EvaluatorRegistry` implements `IEvaluatorCatalog`. Conciseness/relevance are placeholder heuristics (D1–D4 still open for the real ones). |
| W9 | SignalR hub `/hubs/jobs`, event `JobUpdated`, broadcast to all, published only after commit, best-effort (publisher never throws). Single instance for now; multi-instance needs a backplane. |
| W10 | `GET /jobs`: offset pagination (`page`, `pageSize` ≤ 100, default 20), newest first, `totalCount` + `totalPages`. |

Contracts are documented in [api-contracts.md](api-contracts.md).

## Open
| ID | Topic |
|----|-------|
| D1–D4 | Real evaluation requirements: what conciseness and relevance should measure, reference output, evaluator settings. Placeholders are in place (W8). |
| D9 | Out of scope for now: auth, idempotency key, re-queue, cancel. |
