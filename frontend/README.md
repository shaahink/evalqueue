# EvalQueue web

Angular 22 (standalone, zoneless, signals) + Tailwind CSS 4. Talks to the EvalQueue API in `../backend`.

## Run

```sh
npm install
npm start          # http://localhost:4200, API expected at http://localhost:5080
npm test           # Vitest
npm run build
```

The API base URL is in `src/environments/`. The backend's Development CORS policy allows `http://localhost:4200`.

## Layout

One page: the submit form, and below it every job (GET /jobs, paged, filterable), kept live over
SignalR. Click a job to expand its details (GET /jobs/{id}).

```
src/app/
  core/api/              API_BASE_URL token; ProblemDetails -> ApiError
  features/jobs/
    jobs-page.*          the page: form, live list, pager, status filter
    submit/              SubmitJobForm (POST /jobs, field + transport errors, simulate failures)
    details/             JobDetailsPanel (GET /jobs/{id}; re-fetched on every push for that job)
    data/
      job.models.ts      wire types (mirror backend Jobs/Contracts and Realtime/JobsHub.cs)
      jobs-api.ts        HTTP client for /jobs
      jobs-realtime.ts   SignalR /hubs/jobs: "JobUpdated" stream, status, resync after reconnect
      jobs-store.ts      the list: one page, merged with pushes, auto-refresh / stale rules
      job-status.ts      status projection + out-of-order merge rules (pure, tested)
  shared/ui/             status badge
```

Live updates are best-effort (the hub drops messages while disconnected), so the list re-fetches
after every (re)connect.
