import { HttpErrorResponse } from '@angular/common/http';

/** RFC 9457 problem details, as returned by the API for every error (application/problem+json). */
export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  traceId?: string;
  /** Present on validation failures. Keys are request field names, e.g. "parameters.top_p". */
  errors?: Record<string, string[]>;
}

/** What the UI needs to show for a failed request. */
export interface ApiError {
  /** HTTP status; 0 = no response (network/CORS); -1 = not an HTTP error at all. */
  status: number;
  title: string;
  detail?: string;
  /** Quote this when reporting a server error. */
  traceId?: string;
  /** Field errors; empty unless the API returned a validation problem. */
  fieldErrors: Record<string, string[]>;
}

export function toApiError(error: unknown): ApiError {
  if (!(error instanceof HttpErrorResponse)) {
    return { status: -1, title: 'Unexpected error', detail: String(error), fieldErrors: {} };
  }
  if (error.status === 0) {
    return { status: 0, title: 'Cannot reach the API', fieldErrors: {} };
  }

  const body: ProblemDetails | undefined = isObject(error.error) ? error.error : undefined;
  return {
    status: error.status,
    title: body?.title || error.statusText || 'Request failed',
    detail: body?.detail,
    traceId: body?.traceId,
    fieldErrors: isFieldErrors(body?.errors) ? body.errors : {},
  };
}

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

function isFieldErrors(value: unknown): value is Record<string, string[]> {
  return isObject(value) && Object.values(value).every(Array.isArray);
}
