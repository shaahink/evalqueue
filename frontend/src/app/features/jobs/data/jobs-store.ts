import { Injectable, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { Subject, catchError, debounceTime, map, merge, of, switchMap } from 'rxjs';
import { ApiError, toApiError } from '../../../core/api/problem-details';
import { JobState, mergeJobState, stateFromJob, stateFromUpdate } from './job-status';
import { JobListQuery, JobStatus, JobSummary, JobUpdatedMessage } from './job.models';
import { JobsApi } from './jobs-api';
import { JobsRealtime } from './jobs-realtime';

export const PAGE_SIZE = 20;
/** Coalesces bursts (a submit's 202 plus its "submitted" push, many jobs finishing at once). */
export const AUTO_REFRESH_DEBOUNCE_MS = 300;

export interface JobRow {
  /** Fields that never change (id, provider, model, metric, createdAt) come from here. */
  job: JobSummary;
  /** Live queue state, merged from GET /jobs and SignalR pushes. */
  state: JobState;
}

/**
 * The jobs list on the page: one page of GET /jobs (newest first), kept live by SignalR.
 *
 * - A push for a row on screen updates it in place (mergeJobState keeps the newest).
 * - A push for a job that is not on screen but belongs on page 1 (newer than its last row,
 *   matching the filter) reloads page 1.
 * - On later pages, rows are never moved under the user: `stale` turns on instead.
 * - After a (re)connect, the page is re-fetched because pushes may have been missed.
 */
@Injectable({ providedIn: 'root' })
export class JobsStore {
  private readonly api = inject(JobsApi);
  private readonly realtime = inject(JobsRealtime);

  readonly statusFilter = signal<JobStatus | null>(null);
  readonly page = signal(1);

  readonly rows = signal<readonly JobRow[]>([]);
  readonly totalCount = signal(0);
  readonly totalPages = signal(0);
  /** True until the first response (success or error). */
  readonly initialLoading = signal(true);
  readonly loading = signal(false);
  readonly error = signal<ApiError | null>(null);
  /** The list on screen no longer matches the server; offer a refresh. */
  readonly stale = signal(false);

  readonly liveStatus = this.realtime.status;

  private readonly query = computed<JobListQuery>(() => ({
    page: this.page(),
    pageSize: PAGE_SIZE,
    status: this.statusFilter() ?? undefined,
  }));
  private readonly reload$ = new Subject<void>();
  private readonly autoRefresh$ = new Subject<void>();

  constructor() {
    merge(
      toObservable(this.query),
      merge(this.reload$, this.autoRefresh$.pipe(debounceTime(AUTO_REFRESH_DEBOUNCE_MS))).pipe(
        map(() => this.query()),
      ),
    )
      .pipe(
        switchMap((query) => {
          this.loading.set(true);
          return this.api.list(query).pipe(
            map((page) => ({ page, error: null })),
            catchError((err: unknown) => of({ page: null, error: toApiError(err) })),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe(({ page, error }) => {
        this.loading.set(false);
        this.initialLoading.set(false);
        this.error.set(error);
        if (!page) {
          return; // keep the rows we had; the error banner offers a retry
        }
        // The page emptied under us (jobs filtered away): go to the new last page.
        if (page.items.length === 0 && page.totalPages > 0 && page.page > page.totalPages) {
          this.page.set(page.totalPages);
          return;
        }
        const previous = new Map(this.rows().map((r) => [r.job.id, r.state]));
        this.rows.set(
          page.items.map((job) => ({
            job,
            state: mergeJobState(previous.get(job.id), stateFromJob(job)),
          })),
        );
        this.totalCount.set(page.totalCount);
        this.totalPages.set(page.totalPages);
        this.stale.set(false);
      });

    this.realtime.updates$.pipe(takeUntilDestroyed()).subscribe((m) => this.applyUpdate(m));
    this.realtime.resync$.pipe(takeUntilDestroyed()).subscribe(() => this.reload());
    this.realtime.connect();
  }

  reload(): void {
    this.reload$.next();
  }

  setStatusFilter(status: JobStatus | null): void {
    this.statusFilter.set(status);
    this.page.set(1);
  }

  goToPage(page: number): void {
    this.page.set(Math.max(1, page));
  }

  /** After a 202: show the newest jobs so the new one is visible. */
  jobSubmitted(): void {
    if (this.page() === 1 && this.statusFilter() === null) {
      this.autoRefresh$.next();
    } else {
      this.setStatusFilter(null);
    }
  }

  private applyUpdate(message: JobUpdatedMessage): void {
    const rows = this.rows();
    const index = rows.findIndex((r) => r.job.id === message.jobId);
    const filter = this.statusFilter();
    const matchesFilter = filter === null || message.status === filter;

    if (index >= 0) {
      const row = rows[index];
      const state = mergeJobState(row.state, stateFromUpdate(message));
      if (state !== row.state) {
        const next = [...rows];
        next[index] = { job: { ...row.job, status: state.status, score: state.score }, state };
        this.rows.set(next);
        if (!matchesFilter && state.status === message.status) {
          this.stale.set(true); // it left the filter; keep it visible until the user refreshes
        }
      }
      return;
    }

    if (!matchesFilter || !this.belongsOnThisPageOrBefore(message.jobId)) {
      return; // affects only later pages
    }
    if (this.page() === 1) {
      this.autoRefresh$.next();
    } else {
      this.stale.set(true);
    }
  }

  /** UUID v7 ids sort by creation time, the same order as the list (newest first). */
  private belongsOnThisPageOrBefore(jobId: string): boolean {
    const rows = this.rows();
    if (rows.length < PAGE_SIZE) {
      return true;
    }
    return jobId.toLowerCase() > rows[rows.length - 1].job.id.toLowerCase();
  }
}
