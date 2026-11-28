import { Injectable, InjectionToken, OnDestroy, inject, signal } from '@angular/core';
import { HubConnection, HubConnectionBuilder, IRetryPolicy, LogLevel } from '@microsoft/signalr';
import { Observable, Subject } from 'rxjs';
import { API_BASE_URL } from '../../../core/api/api-config';
import { JOBS_HUB_PATH, JOB_UPDATED_EVENT, JobUpdatedMessage } from './job.models';

export type RealtimeStatus = 'connecting' | 'live' | 'reconnecting' | 'offline';

/** Retry delays; the last one repeats forever (the hub is best-effort, the UI never gives up). */
const RETRY_DELAYS_MS = [0, 2_000, 5_000, 10_000, 30_000];
const delayFor = (attempt: number) =>
  RETRY_DELAYS_MS[Math.min(attempt, RETRY_DELAYS_MS.length - 1)];

const retryForever: IRetryPolicy = {
  nextRetryDelayInMilliseconds: (context) => delayFor(context.previousRetryCount),
};

/** Builds the hub connection; replaced in tests. */
export const HUB_CONNECTION_FACTORY = new InjectionToken<(url: string) => HubConnection>(
  'HUB_CONNECTION_FACTORY',
  {
    providedIn: 'root',
    factory: () => (url: string) =>
      new HubConnectionBuilder()
        .withUrl(url)
        .withAutomaticReconnect(retryForever)
        .configureLogging(LogLevel.Warning)
        .build(),
  },
);

/**
 * Connection to the jobs hub (/hubs/jobs). The server sends "JobUpdated" to every client for
 * every committed transition of any job. Delivery is best-effort: anything sent while we were
 * disconnected is lost, so resync$ fires after every (re)connect and listeners re-fetch.
 */
@Injectable({ providedIn: 'root' })
export class JobsRealtime implements OnDestroy {
  private readonly baseUrl = inject(API_BASE_URL);
  private readonly createConnection = inject(HUB_CONNECTION_FACTORY);

  readonly status = signal<RealtimeStatus>('offline');

  private readonly updates = new Subject<JobUpdatedMessage>();
  private readonly resync = new Subject<void>();
  readonly updates$: Observable<JobUpdatedMessage> = this.updates.asObservable();
  /** Emits after each successful (re)connect: updates may have been missed. */
  readonly resync$: Observable<void> = this.resync.asObservable();

  private connection?: HubConnection;
  private startTimer?: ReturnType<typeof setTimeout>;
  private stopped = false;

  /** Idempotent. */
  connect(): void {
    if (this.connection) {
      return;
    }
    const connection = this.createConnection(`${this.baseUrl}${JOBS_HUB_PATH}`);
    this.connection = connection;

    connection.on(JOB_UPDATED_EVENT, (message: JobUpdatedMessage) => this.updates.next(message));
    connection.onreconnecting(() => this.status.set('reconnecting'));
    connection.onreconnected(() => this.connected());
    // Automatic reconnect never gives up, so onclose means the first start failed or the
    // connection was closed before it was ever established: start again ourselves.
    connection.onclose(() => {
      if (!this.stopped) {
        this.status.set('offline');
        this.scheduleStart(1);
      }
    });

    void this.start(0);
  }

  ngOnDestroy(): void {
    this.stopped = true;
    clearTimeout(this.startTimer);
    void this.connection?.stop();
  }

  private async start(attempt: number): Promise<void> {
    if (this.stopped || !this.connection) {
      return;
    }
    this.status.set(attempt === 0 ? 'connecting' : 'reconnecting');
    try {
      await this.connection.start();
      this.connected();
    } catch {
      // API down or CORS refused: keep trying; the list still works over HTTP.
      this.status.set('offline');
      this.scheduleStart(attempt + 1);
    }
  }

  private scheduleStart(attempt: number): void {
    clearTimeout(this.startTimer);
    this.startTimer = setTimeout(() => void this.start(attempt), delayFor(attempt));
  }

  private connected(): void {
    this.status.set('live');
    this.resync.next();
  }
}
