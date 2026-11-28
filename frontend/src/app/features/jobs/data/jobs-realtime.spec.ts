import { TestBed } from '@angular/core/testing';
import { HubConnection } from '@microsoft/signalr';
import { API_BASE_URL } from '../../../core/api/api-config';
import { JobUpdatedMessage } from './job.models';
import { HUB_CONNECTION_FACTORY, JobsRealtime } from './jobs-realtime';

/** The parts of HubConnection that JobsRealtime uses. */
class FakeConnection {
  handlers = new Map<string, (m: unknown) => void>();
  reconnecting?: () => void;
  reconnected?: () => void;
  closed?: () => void;
  startResults: Array<'ok' | 'fail'> = [];
  starts = 0;

  on(event: string, handler: (m: unknown) => void) {
    this.handlers.set(event, handler);
  }
  onreconnecting(cb: () => void) {
    this.reconnecting = cb;
  }
  onreconnected(cb: () => void) {
    this.reconnected = cb;
  }
  onclose(cb: () => void) {
    this.closed = cb;
  }
  start() {
    this.starts++;
    return this.startResults.shift() === 'fail'
      ? Promise.reject(new Error('refused'))
      : Promise.resolve();
  }
  stop() {
    return Promise.resolve();
  }
}

describe('JobsRealtime', () => {
  let connection: FakeConnection;
  let url: string | undefined;
  let realtime: JobsRealtime;

  beforeEach(() => {
    vi.useFakeTimers();
    connection = new FakeConnection();
    TestBed.configureTestingModule({
      providers: [
        { provide: API_BASE_URL, useValue: 'http://api' },
        {
          provide: HUB_CONNECTION_FACTORY,
          useValue: (u: string) => {
            url = u;
            return connection as unknown as HubConnection;
          },
        },
      ],
    });
    realtime = TestBed.inject(JobsRealtime);
  });

  afterEach(() => vi.useRealTimers());

  it('connect_Started_IsLiveAndResyncs', async () => {
    const resyncs: void[] = [];
    realtime.resync$.subscribe((v) => resyncs.push(v));

    realtime.connect();
    await vi.advanceTimersByTimeAsync(0);

    expect(url).toBe('http://api/hubs/jobs');
    expect(realtime.status()).toBe('live');
    expect(resyncs.length).toBe(1);
  });

  it('connect_CalledTwice_ConnectsOnce', async () => {
    realtime.connect();
    realtime.connect();
    await vi.advanceTimersByTimeAsync(0);

    expect(connection.starts).toBe(1);
  });

  it('jobUpdated_Event_IsForwarded', async () => {
    const received: JobUpdatedMessage[] = [];
    realtime.updates$.subscribe((m) => received.push(m));
    realtime.connect();
    await vi.advanceTimersByTimeAsync(0);

    const message = { jobId: 'j1', status: 'Processing' } as JobUpdatedMessage;
    connection.handlers.get('JobUpdated')!(message);

    expect(received).toEqual([message]);
  });

  it('start_Fails_IsOfflineThenRetries', async () => {
    connection.startResults = ['fail', 'ok'];

    realtime.connect();
    await vi.advanceTimersByTimeAsync(0);
    expect(realtime.status()).toBe('offline');

    await vi.advanceTimersByTimeAsync(2_000);
    expect(connection.starts).toBe(2);
    expect(realtime.status()).toBe('live');
  });

  it('reconnect_Cycle_ReportsStatusAndResyncs', async () => {
    const resyncs: void[] = [];
    realtime.resync$.subscribe((v) => resyncs.push(v));
    realtime.connect();
    await vi.advanceTimersByTimeAsync(0);

    connection.reconnecting!();
    expect(realtime.status()).toBe('reconnecting');
    connection.reconnected!();

    expect(realtime.status()).toBe('live');
    expect(resyncs.length).toBe(2);
  });
});
