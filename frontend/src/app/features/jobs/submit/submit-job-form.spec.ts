import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { API_BASE_URL } from '../../../core/api/api-config';
import { SubmitJobForm, SubmittedJob } from './submit-job-form';

describe('SubmitJobForm', () => {
  let fixture: ComponentFixture<SubmitJobForm>;
  let http: HttpTestingController;
  let el: HTMLElement;
  let emitted: SubmittedJob[];

  beforeEach(async () => {
    TestBed.configureTestingModule({
      imports: [SubmitJobForm],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: API_BASE_URL, useValue: 'http://api' },
      ],
    });
    fixture = TestBed.createComponent(SubmitJobForm);
    http = TestBed.inject(HttpTestingController);
    el = fixture.nativeElement as HTMLElement;
    emitted = [];
    fixture.componentInstance.submitted.subscribe((job) => emitted.push(job));
    await fixture.whenStable();
  });

  afterEach(() => http.verify());

  const field = <T extends HTMLElement>(id: string) => el.querySelector<T>(`#${id}`)!;

  const type = (id: string, value: string) => {
    const input = field<HTMLInputElement | HTMLTextAreaElement>(id);
    input.value = value;
    input.dispatchEvent(new Event('input'));
  };

  const choose = (id: string, value: string) => {
    const select = field<HTMLSelectElement>(id);
    select.value = value;
    select.dispatchEvent(new Event('change'));
  };

  const submit = async () => {
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
  };

  const settle = () => fixture.whenStable();
  const alertText = () => el.querySelector('[role="alert"]')?.textContent ?? '';
  /** The error shown for a control: in its wrapper div, or its fieldset for the inline simulate row. */
  const errorUnder = (id: string) =>
    (id === 'failTimes' ? field(id).closest('fieldset')! : field(id).parentElement!)
      .querySelector('.field-error')
      ?.textContent?.trim();

  it('submit_EmptyPrompt_ShowsRequiredAndSendsNothing', async () => {
    await submit();

    expect(errorUnder('prompt')).toBe('Required.');
    http.expectNone('http://api/jobs');
  });

  it('submit_WhitespacePrompt_ShowsBlankError', async () => {
    type('prompt', '   ');
    await submit();

    expect(errorUnder('prompt')).toBe('Cannot be only whitespace.');
  });

  it('typePrompt_Emoji_CountsCodePointsLikeServer', async () => {
    type('prompt', '\u{1F600}\u{1F600}a');
    await settle();

    expect(el.textContent).toContain('3 / 32,000');
  });

  it('submit_TemperatureOutOfRange_ShowsRangeError', async () => {
    type('prompt', 'hello');
    type('temperature', '3');
    await submit();

    expect(errorUnder('temperature')).toBe('Must be at most 2.');
    http.expectNone('http://api/jobs');
  });

  it('submit_ValidForm_PostsRequestWithOnlyGivenParametersAndEmits', async () => {
    type('prompt', 'Summarise this');
    choose('provider', 'anthropic');
    choose('evaluatorMetric', 'relevance');
    type('maxTokens', '256');
    await submit();

    const req = http.expectOne('http://api/jobs');
    expect(req.request.body).toEqual({
      prompt: 'Summarise this',
      provider: 'anthropic',
      model: 'claude-opus-5-5',
      evaluatorMetric: 'relevance',
      parameters: { max_tokens: 256 },
    });
    req.flush({ jobId: 'job-1', status: 'Queued' }, { status: 202, statusText: 'Accepted' });
    await settle();

    expect(emitted).toEqual([
      { request: req.request.body, response: { jobId: 'job-1', status: 'Queued' } },
    ]);
    expect(field<HTMLTextAreaElement>('prompt').value).toBe('');
    expect(field<HTMLSelectElement>('provider').value).toBe('anthropic');
  });

  it('submit_SimulateFailures_SendsSimulateDirective', async () => {
    type('prompt', 'hi');
    type('failTimes', '2');
    choose('failureKind', 'permanent');
    await submit();

    const req = http.expectOne('http://api/jobs');
    expect(req.request.body.parameters).toEqual({
      simulate: { failTimes: 2, failureKind: 'permanent' },
    });
    req.flush({ jobId: 'job-1', status: 'Queued' });
  });

  it('submit_SimulateRejectedByServer_ShowsErrorUnderControl', async () => {
    type('prompt', 'hi');
    type('failTimes', '2');
    await submit();

    http
      .expectOne('http://api/jobs')
      .flush(
        { status: 400, errors: { 'parameters.simulate': ['Unknown key.'] } },
        { status: 400, statusText: 'Bad Request' },
      );
    await settle();

    expect(errorUnder('failTimes')).toBe('Unknown key.');
  });

  it('submit_NoParameters_OmitsParameters', async () => {
    type('prompt', 'hi');
    await submit();

    const req = http.expectOne('http://api/jobs');
    expect('parameters' in req.request.body).toBe(false);
    req.flush({ jobId: 'job-1', status: 'Queued' });
  });

  it('submit_WhileInFlight_SendsOnlyOneRequest', async () => {
    type('prompt', 'hi');
    await submit();
    await submit();

    const reqs = http.match('http://api/jobs');
    expect(reqs.length).toBe(1);
    expect(
      field<HTMLButtonElement>('prompt').closest('form')!.querySelector('button')!.disabled,
    ).toBe(true);
    reqs[0].flush({ jobId: 'job-1', status: 'Queued' });
  });

  it('submit_ValidationProblem_MapsErrorsToFieldsAndListsUnknownKeys', async () => {
    type('prompt', 'hi');
    await submit();

    http.expectOne('http://api/jobs').flush(
      {
        title: 'One or more validation errors occurred.',
        status: 400,
        errors: {
          model: ["Model 'gpt-5' is not supported for provider 'openai'."],
          'parameters.top_p': ['Must be a number between 0 and 1.'],
          parameters: ['Parameters must be at most 16384 bytes of JSON.'],
        },
      },
      { status: 400, statusText: 'Bad Request' },
    );
    await settle();

    expect(errorUnder('model')).toBe("Model 'gpt-5' is not supported for provider 'openai'.");
    expect(errorUnder('topP')).toBe('Must be a number between 0 and 1.');
    expect(alertText()).toContain('Fix the highlighted fields.');
    expect(alertText()).toContain('Parameters must be at most 16384 bytes of JSON.');
    expect(emitted).toEqual([]);
  });

  it('submit_ServerFieldErrorThenEdit_ClearsServerError', async () => {
    type('prompt', 'hi');
    await submit();
    http.expectOne('http://api/jobs').flush(
      {
        status: 400,
        errors: { prompt: ['Prompt is empty after removing invisible and control characters.'] },
      },
      { status: 400, statusText: 'Bad Request' },
    );
    await settle();
    expect(errorUnder('prompt')).toContain('empty after removing');

    type('prompt', 'hello');
    await settle();

    expect(errorUnder('prompt')).toBeUndefined();
  });

  it('submit_ApiUnreachable_ShowsConnectionError', async () => {
    type('prompt', 'hi');
    await submit();

    http.expectOne('http://api/jobs').error(new ProgressEvent('error'), { status: 0 });
    await settle();

    expect(alertText()).toContain('Cannot reach the API');
    expect(
      field<HTMLButtonElement>('prompt').closest('form')!.querySelector('button')!.disabled,
    ).toBe(false);
  });

  it('submit_PayloadTooLarge_ShowsSizeError', async () => {
    type('prompt', 'hi');
    await submit();

    http
      .expectOne('http://api/jobs')
      .flush(
        { status: 413, title: 'Payload Too Large' },
        { status: 413, statusText: 'Payload Too Large' },
      );
    await settle();

    expect(alertText()).toContain('The request is too large');
  });

  it('submit_ServerError_WarnsJobMayExist', async () => {
    type('prompt', 'hi');
    await submit();

    http
      .expectOne('http://api/jobs')
      .flush(
        { status: 500, title: 'An error occurred', traceId: '00-trace-01-00' },
        { status: 500, statusText: 'Internal Server Error' },
      );
    await settle();

    expect(alertText()).toContain('It may still have been queued');
    expect(alertText()).toContain('Reference: 00-trace-01-00');
  });

  it('changeProvider_ModelNotOffered_ResetsToProvidersFirstModel', async () => {
    choose('provider', 'anthropic');
    await settle();

    expect(field<HTMLSelectElement>('model').value).toBe('claude-opus-5-5');
    expect([...field<HTMLSelectElement>('model').options].map((o) => o.value)).toEqual([
      'claude-opus-5-5',
      'claude-sonnet-5-5',
      'claude-haiku-5-5',
    ]);
  });
});
