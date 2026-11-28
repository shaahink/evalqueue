import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { API_BASE_URL } from '../../../core/api/api-config';
import { JobsApi } from './jobs-api';
import { SubmitJobRequest } from './job.models';

describe('JobsApi', () => {
  let api: JobsApi;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: API_BASE_URL, useValue: 'http://api' },
      ],
    });
    api = TestBed.inject(JobsApi);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('submit_ValidRequest_PostsJsonToJobs', () => {
    const request: SubmitJobRequest = {
      prompt: 'hi',
      provider: 'openai',
      model: 'gpt-5',
      evaluatorMetric: 'conciseness',
    };

    api.submit(request).subscribe();

    const req = http.expectOne('http://api/jobs');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual(request);
    req.flush({ jobId: 'abc', status: 'Queued' });
  });

  it('get_Id_RequestsJobById', () => {
    api.get('abc').subscribe();

    const req = http.expectOne('http://api/jobs/abc');
    expect(req.request.method).toBe('GET');
    req.flush({});
  });

  it('list_WithStatus_SendsPagingAndStatusParams', () => {
    api.list({ page: 2, pageSize: 20, status: 'Failed' }).subscribe();

    const req = http.expectOne((r) => r.url === 'http://api/jobs');
    expect(req.request.params.get('page')).toBe('2');
    expect(req.request.params.get('pageSize')).toBe('20');
    expect(req.request.params.get('status')).toBe('Failed');
    req.flush({ items: [], page: 2, pageSize: 20, totalCount: 0 });
  });

  it('list_NoQuery_SendsNoParamsSoServerDefaultsApply', () => {
    api.list().subscribe();

    const req = http.expectOne((r) => r.url === 'http://api/jobs');
    expect(req.request.params.keys()).toEqual([]);
    req.flush({ items: [], page: 1, pageSize: 20, totalCount: 0 });
  });
});
