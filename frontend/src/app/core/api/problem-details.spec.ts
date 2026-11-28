import { HttpErrorResponse } from '@angular/common/http';
import { toApiError } from './problem-details';

describe('toApiError', () => {
  it('toApiError_ValidationProblem_KeepsFieldErrorsAndTraceId', () => {
    const error = new HttpErrorResponse({
      status: 400,
      error: {
        title: 'One or more validation errors occurred.',
        errors: { prompt: ['Prompt is required.'] },
        traceId: '00-abc-01-00',
      },
    });

    expect(toApiError(error)).toEqual({
      status: 400,
      title: 'One or more validation errors occurred.',
      detail: undefined,
      traceId: '00-abc-01-00',
      fieldErrors: { prompt: ['Prompt is required.'] },
    });
  });

  it('toApiError_NoResponse_IsStatusZero', () => {
    const error = new HttpErrorResponse({ status: 0, error: new ProgressEvent('error') });

    expect(toApiError(error)).toMatchObject({ status: 0, fieldErrors: {} });
  });

  it('toApiError_NonJsonBody_FallsBackToStatusText', () => {
    const error = new HttpErrorResponse({
      status: 502,
      statusText: 'Bad Gateway',
      error: '<html>proxy error</html>',
    });

    expect(toApiError(error)).toMatchObject({ status: 502, title: 'Bad Gateway', fieldErrors: {} });
  });

  it('toApiError_NotAnHttpError_IsStatusMinusOne', () => {
    expect(toApiError(new TypeError('boom'))).toMatchObject({ status: -1 });
  });
});
