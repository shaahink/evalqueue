import { DatePipe, DecimalPipe, KeyValuePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { StatusBadge } from '../../shared/ui/status-badge';
import { projectStatus } from './data/job-status';
import { JOB_STATUSES, JobStatus } from './data/job.models';
import { JobsStore } from './data/jobs-store';
import { JobDetailsPanel } from './details/job-details';
import { SubmitJobForm, SubmittedJob } from './submit/submit-job-form';

/** The whole app: submit a job, browse all jobs (live via SignalR), expand one for details. */
@Component({
  selector: 'app-jobs-page',
  imports: [SubmitJobForm, StatusBadge, JobDetailsPanel, DatePipe, DecimalPipe, KeyValuePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './jobs-page.html',
})
export class JobsPage {
  protected readonly store = inject(JobsStore);
  protected readonly statuses = JOB_STATUSES;
  protected readonly project = projectStatus;
  /** The expanded row. */
  protected readonly selectedId = signal<string | null>(null);

  protected onSubmitted({ response }: SubmittedJob): void {
    this.selectedId.set(response.jobId);
    this.store.jobSubmitted();
  }

  protected toggle(id: string): void {
    this.selectedId.update((current) => (current === id ? null : id));
  }

  protected onFilterChange(value: string): void {
    this.store.setStatusFilter(value ? (value as JobStatus) : null);
  }
}
