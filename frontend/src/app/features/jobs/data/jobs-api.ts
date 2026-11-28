import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_BASE_URL } from '../../../core/api/api-config';
import {
  JobDetails,
  JobListQuery,
  JobSummary,
  PagedResponse,
  SubmitJobRequest,
  SubmitJobResponse,
} from './job.models';

/** Thin HTTP client for /jobs. No state, no retries: callers decide how to poll. */
@Injectable({ providedIn: 'root' })
export class JobsApi {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = inject(API_BASE_URL);

  submit(request: SubmitJobRequest): Observable<SubmitJobResponse> {
    return this.http.post<SubmitJobResponse>(`${this.baseUrl}/jobs`, request);
  }

  get(id: string): Observable<JobDetails> {
    return this.http.get<JobDetails>(`${this.baseUrl}/jobs/${encodeURIComponent(id)}`);
  }

  list(query: JobListQuery = {}): Observable<PagedResponse<JobSummary>> {
    let params = new HttpParams();
    if (query.page !== undefined) params = params.set('page', query.page);
    if (query.pageSize !== undefined) params = params.set('pageSize', query.pageSize);
    if (query.status) params = params.set('status', query.status);
    return this.http.get<PagedResponse<JobSummary>>(`${this.baseUrl}/jobs`, { params });
  }
}
