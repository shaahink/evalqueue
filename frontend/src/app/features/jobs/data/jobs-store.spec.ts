import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Subject } from 'rxjs';
import { API_BASE_URL } from '../../../core/api/api-config';
import { JobSummary, JobUpdatedMessage, PagedResponse } from './job.models';
import { JobsRealtime, RealtimeStatus } from './jobs-realtime';
import { AUTO_REFRESH_DEBOUNCE_MS, JobsStore, PAGE_SIZE } from './jobs-store';

class FakeRealtime {
  readonly status = signal<RealtimeStatus>('live');
  readonly updates = new Subject<JobUpdatedMessage>();
  readonly resync = new Subject<void>();
  readonly updates$ = this.updates.asObservable();
  readonly resync$ = this.resync.asObservable();
  connected = false;
  connect() {
    this.connected = true;
  }
}

/** UUID v7-like ids: a larger number = created later. */
const id = (n: number) => `01a222e8-0000-7000-8000-${n.toString().padStart(12, '0')}`;

const job = (n: number, overrides: Partial<JobSummary> = {}): JobSummary => ({
  id: id(n),
  status: 'Queued',
  provider: 'openai',
  model: 'gpt-5',
  evaluatorMetric: 'conciseness',
  attemptCount: 0,
  maxAttempts: 3,
  score: null,
  createdAt: '2026-11-28T10:00:00Z',
  updatedAt: '2026-11-28T10:00:00Z',
  completedAt: null,
  ...overrides,
});

const pageOf = (
  items: JobSummary[],
  page = 1,
  totalCount = items.length,
): PagedResponse<JobSummary> => ({
  items,
  page,
  pageSize: PAGE_SIZE,
  totalCount,
  totalPages: Math.ceil(totalCount / PAGE_SIZE),
});

const update = (n: number, overrides: Partial<JobUpdatedMessage> = {}): JobUpdatedMessage => ({
  jobId: id(n),
  status: 'Processing',
  attemptCount: 1,
  maxAttempts: 3,
  nextAttemptAt: '2026-11-28T10:00:00Z',
  lastError: null,
  score: null,
  updatedAt: '2026-11-28T10:00:01Z',
  completedAt: null,
  ...overrides,
});

describe('JobsStore', () => {
  let store: JobsStore;
  let http: HttpTestingController;
  let realtime: FakeRealtime;

  const expectList = (): TestRequest => http.expectOne((r) => r.url === 'http://api/jobs');

  beforeEach(() => {
    realtime = new FakeRealtime();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: API_BASE_URL, useValue: 'http://api' },
        { provide: JobsRealtime, useValue: realtime },
      ],
    });
    store = TestBed.inject(JobsStore);
    http = TestBed.inject(HttpTestingController);
    TestBed.tick();
  });

  afterEach(() => {
    vi.useRealTimers();
    http.verify();
  });

  it('create_Default_LoadsFirstPageAndConnects', () => {
    const req = expectList();
    expect(req.request.params.get('page')).toBe('1');
    expect(req.request.params.get('pageSize')).toBe(String(PAGE_SIZE));
    expect(req.request.params.has('status')).toBe(false);
    req.flush(pageOf([job(2), job(1)]));

    expect(store.rows().map((r) => r.job.id)).toEqual([id(2), id(1)]);
    expect(store.totalCount()).toBe(2);
    expect(store.initialLoading()).toBe(false);
    expect(realtime.connected).toBe(true);
  });

  it('setStatusFilter_OnLaterPage_ResetsToFirstPageWithFilter', () => {
    expectList().flush(pageOf([job(1)], 1, 45));
    store.goToPage(3);
    TestBed.tick();
    expectList().flush(pageOf([job(1)], 3, 45));

    store.setStatusFilter('Failed');
    TestBed.tick();

    const req = expectList();
    expect(req.request.params.get('page')).toBe('1');
    expect(req.request.params.get('status')).toBe('Failed');
    req.flush(pageOf([]));
  });

  it('listError_Unreachable_KeepsRowsAndExposesError', () => {
    expectList().flush(pageOf([job(1)]));

    store.reload();
    expectList().error(new ProgressEvent('error'), { status: 0 });

    expect(store.error()?.status).toBe(0);
    expect(store.rows().length).toBe(1);
  });

  it('push_ForRowOnScreen_UpdatesStateInPlace', () => {
    expectList().flush(pageOf([job(1)]));

    realtime.updates.next(
      update(1, { status: 'Succeeded', score: 0.9, updatedAt: '2026-11-28T10:00:05Z' }),
    );

    expect(store.rows()[0].state).toMatchObject({ status: 'Succeeded', score: 0.9 });
    expect(store.rows()[0].job.status).toBe('Succeeded');
    http.expectNone((r) => r.url === 'http://api/jobs');
  });

  it('push_OlderThanRow_IsIgnored', () => {
    expectList().flush(
      pageOf([job(1, { status: 'Processing', updatedAt: '2026-11-28T10:00:05Z' })]),
    );

    realtime.updates.next(update(1, { status: 'Queued', updatedAt: '2026-11-28T10:00:01Z' }));

    expect(store.rows()[0].state.status).toBe('Processing');
  });

  it('listResponse_OlderThanPush_KeepsPushedState', () => {
    expectList().flush(pageOf([job(1)]));
    realtime.updates.next(update(1, { status: 'Succeeded', updatedAt: '2026-11-28T10:00:05Z' }));

    store.reload();
    // A response that was produced before the push (stale read) must not regress the row.
    expectList().flush(
      pageOf([job(1, { status: 'Processing', updatedAt: '2026-11-28T10:00:03Z' })]),
    );

    expect(store.rows()[0].state.status).toBe('Succeeded');
  });

  it('push_NewJobOnFirstPage_ReloadsOnceAfterDebounce', () => {
    vi.useFakeTimers();
    expectList().flush(pageOf([job(1)]));

    realtime.updates.next(update(2, { status: 'Queued', attemptCount: 0 }));
    realtime.updates.next(update(3, { status: 'Queued', attemptCount: 0 }));
    http.expectNone((r) => r.url === 'http://api/jobs');
    vi.advanceTimersByTime(AUTO_REFRESH_DEBOUNCE_MS);

    expectList().flush(pageOf([job(3), job(2), job(1)]));
    expect(store.rows().length).toBe(3);
  });

  it('push_NewJobOnLaterPage_MarksStaleWithoutReloading', () => {
    expectList().flush(pageOf([job(50)], 1, 45));
    store.goToPage(2);
    TestBed.tick();
    expectList().flush(pageOf([job(30)], 2, 45));

    realtime.updates.next(update(99, { status: 'Queued', attemptCount: 0 }));

    expect(store.stale()).toBe(true);
    expect(store.rows().map((r) => r.job.id)).toEqual([id(30)]);
  });

  it('push_NotMatchingFilter_IsIgnored', () => {
    expectList().flush(pageOf([]));
    store.setStatusFilter('Failed');
    TestBed.tick();
    expectList().flush(pageOf([]));

    realtime.updates.next(update(5, { status: 'Processing' }));

    expect(store.stale()).toBe(false);
  });

  it('push_RowLeavesFilter_KeepsRowAndMarksStale', () => {
    expectList().flush(pageOf([]));
    store.setStatusFilter('Processing');
    TestBed.tick();
    expectList().flush(pageOf([job(1, { status: 'Processing', attemptCount: 1 })]));

    realtime.updates.next(update(1, { status: 'Succeeded', updatedAt: '2026-11-28T10:00:05Z' }));

    expect(store.rows()[0].state.status).toBe('Succeeded');
    expect(store.stale()).toBe(true);
  });

  it('resync_AfterReconnect_ReloadsPage', () => {
    expectList().flush(pageOf([job(1)]));

    realtime.resync.next();

    expectList().flush(pageOf([job(1)]));
  });

  it('jobSubmitted_WithFilter_ClearsFilterToShowNewJob', () => {
    expectList().flush(pageOf([]));
    store.setStatusFilter('Failed');
    TestBed.tick();
    expectList().flush(pageOf([]));

    store.jobSubmitted();
    TestBed.tick();

    const req = expectList();
    expect(req.request.params.has('status')).toBe(false);
    req.flush(pageOf([job(1)]));
  });
});
