import { DatePipe, DecimalPipe, JsonPipe, KeyValuePipe, LowerCasePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { Subject, catchError, distinctUntilChanged, map, merge, of, switchMap } from 'rxjs';
import { ApiError, toApiError } from '../../../core/api/problem-details';
import { AttemptOutcome, JobDetails, PromptRiskSignal } from '../data/job.models';
import { JobsApi } from '../data/jobs-api';

const RISK_LABELS: Record<PromptRiskSignal, string> = {
  instruction_override: 'Tries to override instructions',
  role_marker_spoofing: 'Spoofs role markers (system/assistant)',
  system_prompt_extraction: 'Tries to extract the system prompt',
};

const OUTCOME_LABELS: Record<AttemptOutcome, string> = {
  InProgress: 'In progress',
  Succeeded: 'Succeeded',
  RetryScheduled: 'Failed, retry scheduled',
  DeadLettered: 'Failed, gave up',
  LeaseExpired: 'Worker lost (lease expired)',
  Released: 'Released on shutdown',
};

/**
 * GET /jobs/{id} for the expanded row. Re-fetches whenever `version` (the row's updatedAt) changes,
 * so SignalR pushes pull in attempts, the response and the evaluation. Keeps showing the last
 * good copy while a refresh is in flight.
 */
@Component({
  selector: 'app-job-details',
  imports: [DatePipe, DecimalPipe, JsonPipe, KeyValuePipe, LowerCasePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './job-details.html',
})
export class JobDetailsPanel {
  private readonly api = inject(JobsApi);

  readonly jobId = input.required<string>();
  readonly version = input<string | null>(null);

  protected readonly details = signal<JobDetails | null>(null);
  protected readonly error = signal<ApiError | null>(null);
  protected readonly loading = signal(true);
  protected readonly hasParameters = computed(
    () => Object.keys(this.details()?.parameters ?? {}).length > 0,
  );

  private readonly retry$ = new Subject<void>();

  constructor() {
    const key = computed(() => ({ id: this.jobId(), version: this.version() }));
    merge(
      toObservable(key).pipe(
        distinctUntilChanged((a, b) => a.id === b.id && a.version === b.version),
      ),
      this.retry$.pipe(map(() => key())),
    )
      .pipe(
        switchMap(({ id }) => {
          if (this.details()?.id !== id) {
            this.details.set(null); // never show another job's details while loading
          }
          this.loading.set(true);
          return this.api.get(id).pipe(
            map((details) => ({ details, error: null })),
            catchError((err: unknown) => of({ details: null, error: toApiError(err) })),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe(({ details, error }) => {
        this.loading.set(false);
        this.error.set(error);
        if (details) {
          this.details.set(details);
        }
      });
  }

  protected retry(): void {
    this.retry$.next();
  }

  /** Unknown values (added on the backend later) are shown as sent. */
  protected riskLabel(signal: string): string {
    return (RISK_LABELS as Record<string, string>)[signal] ?? signal;
  }

  protected outcomeLabel(outcome: string): string {
    return (OUTCOME_LABELS as Record<string, string>)[outcome] ?? outcome;
  }

  protected isScalar(value: unknown): boolean {
    return value === null || ['string', 'number', 'boolean'].includes(typeof value);
  }
}
