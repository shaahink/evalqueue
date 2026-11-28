import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  output,
  signal,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  NonNullableFormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { finalize } from 'rxjs';
import { ApiError, toApiError } from '../../../core/api/problem-details';
import {
  EVALUATOR_METRICS,
  LlmProvider,
  MODELS_BY_PROVIDER,
  SubmitJobRequest,
  SubmitJobResponse,
} from '../data/job.models';
import { JobsApi } from '../data/jobs-api';

export interface SubmittedJob {
  request: SubmitJobRequest;
  response: SubmitJobResponse;
}

/** Backend limits (Submission:MaxPromptLength, parameter ranges in SubmitJobValidator). */
const MAX_PROMPT_LENGTH = 32_000;
const MAX_INT32 = 2_147_483_647;

const PROVIDER_LABELS: Record<LlmProvider, string> = { openai: 'OpenAI', anthropic: 'Anthropic' };

type FieldName =
  | 'prompt'
  | 'provider'
  | 'model'
  | 'evaluatorMetric'
  | 'temperature'
  | 'topP'
  | 'maxTokens'
  | 'failTimes';

/** Failure kinds accepted by parameters.simulate (backend SimulationDirective). */
export const SIMULATED_FAILURE_KINDS = ['transient', 'permanent', 'timeout'] as const;
type SimulatedFailureKind = (typeof SIMULATED_FAILURE_KINDS)[number];
const MAX_FAIL_TIMES = 10;

/** Server error keys -> form control names. Keys are compared lower-cased. */
const SERVER_FIELDS: Partial<Record<string, FieldName>> = {
  prompt: 'prompt',
  provider: 'provider',
  model: 'model',
  evaluatormetric: 'evaluatorMetric',
  'parameters.temperature': 'temperature',
  'parameters.top_p': 'topP',
  'parameters.max_tokens': 'maxTokens',
  'parameters.simulate': 'failTimes',
};

const notBlank = (control: AbstractControl<string>): ValidationErrors | null =>
  control.value && control.value.trim().length === 0 ? { blank: true } : null;

const codePointLength = (value: string): number => {
  let count = 0;
  for (const _ of value) count++;
  return count;
};

/** Like Validators.maxLength, but counts code points as the server does. */
const maxCodePoints =
  (max: number) =>
  (control: AbstractControl<string>): ValidationErrors | null => {
    const actual = codePointLength(control.value ?? '');
    return actual > max ? { maxlength: { requiredLength: max, actualLength: actual } } : null;
  };

const wholeNumber = (control: AbstractControl<number | null>): ValidationErrors | null =>
  control.value !== null && !Number.isInteger(control.value) ? { wholeNumber: true } : null;

/** Form for POST /jobs. The server is authoritative; client checks only catch the obvious early. */
@Component({
  selector: 'app-submit-job-form',
  imports: [ReactiveFormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './submit-job-form.html',
})
export class SubmitJobForm {
  private readonly api = inject(JobsApi);
  private readonly fb = inject(NonNullableFormBuilder);

  readonly submitted = output<SubmittedJob>();

  protected readonly providers = Object.keys(MODELS_BY_PROVIDER) as LlmProvider[];
  protected readonly providerLabels = PROVIDER_LABELS;
  protected readonly metrics = EVALUATOR_METRICS;
  protected readonly maxPromptLength = MAX_PROMPT_LENGTH;
  protected readonly failureKinds = SIMULATED_FAILURE_KINDS;

  protected readonly form = this.fb.group({
    prompt: ['', [Validators.required, notBlank, maxCodePoints(MAX_PROMPT_LENGTH)]],
    provider: this.fb.control<LlmProvider>('openai', Validators.required),
    model: [MODELS_BY_PROVIDER.openai[0], Validators.required],
    evaluatorMetric: [EVALUATOR_METRICS[0], Validators.required],
    temperature: this.fb.control<number | null>(null, [Validators.min(0), Validators.max(2)]),
    topP: this.fb.control<number | null>(null, [Validators.min(0), Validators.max(1)]),
    maxTokens: this.fb.control<number | null>(null, [
      Validators.min(1),
      Validators.max(MAX_INT32),
      wholeNumber,
    ]),
    /** parameters.simulate: Development only; forces the first N attempts to fail. */
    failTimes: this.fb.control<number | null>(null, [
      Validators.min(0),
      Validators.max(MAX_FAIL_TIMES),
      wholeNumber,
    ]),
    failureKind: this.fb.control<SimulatedFailureKind>('transient'),
  });

  private readonly provider = toSignal(this.form.controls.provider.valueChanges, {
    initialValue: this.form.controls.provider.value,
  });
  protected readonly models = computed(() => MODELS_BY_PROVIDER[this.provider()] ?? []);
  private readonly promptText = toSignal(this.form.controls.prompt.valueChanges, {
    initialValue: '',
  });
  /** Code points, as the server counts them (an emoji is 1, not 2 UTF-16 units). */
  protected readonly promptLength = computed(() => codePointLength(this.promptText()));

  protected readonly submitting = signal(false);
  /** Errors that are not tied to one field: transport, 413, 5xx, or unmapped server keys. */
  protected readonly error = signal<{ message: string; details: string[] } | null>(null);

  constructor() {
    // Keep the model valid for the chosen provider.
    this.form.controls.provider.valueChanges.pipe(takeUntilDestroyed()).subscribe((provider) => {
      const models = MODELS_BY_PROVIDER[provider] ?? [];
      if (!models.includes(this.form.controls.model.value)) {
        this.form.controls.model.setValue(models[0] ?? '');
      }
    });
  }

  protected submit(): void {
    if (this.submitting()) {
      return;
    }
    this.error.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const request = this.toRequest();
    this.submitting.set(true);
    this.api
      .submit(request)
      .pipe(finalize(() => this.submitting.set(false)))
      .subscribe({
        next: (response) => {
          this.submitted.emit({ request, response });
          // Keep provider/model/metric/parameters for the next job; clear only the prompt.
          this.form.controls.prompt.reset();
        },
        error: (err: unknown) => this.showError(toApiError(err)),
      });
  }

  protected fieldError(name: FieldName): string | null {
    const control = this.form.controls[name];
    if (!control.touched || !control.errors) {
      return null;
    }
    const e = control.errors;
    if (e['server']) return e['server'];
    if (e['required']) return 'Required.';
    if (e['blank']) return 'Cannot be only whitespace.';
    if (e['maxlength'])
      return `At most ${e['maxlength'].requiredLength.toLocaleString()} characters.`;
    if (e['min']) return `Must be at least ${e['min'].min}.`;
    if (e['max']) return `Must be at most ${e['max'].max}.`;
    if (e['wholeNumber']) return 'Must be a whole number.';
    return 'Invalid value.';
  }

  private toRequest(): SubmitJobRequest {
    const v = this.form.getRawValue();
    const parameters: Record<string, unknown> = {};
    if (v.temperature !== null) parameters['temperature'] = v.temperature;
    if (v.topP !== null) parameters['top_p'] = v.topP;
    if (v.maxTokens !== null) parameters['max_tokens'] = v.maxTokens;
    if (v.failTimes)
      parameters['simulate'] = { failTimes: v.failTimes, failureKind: v.failureKind };

    return {
      prompt: v.prompt,
      provider: v.provider,
      model: v.model,
      evaluatorMetric: v.evaluatorMetric,
      ...(Object.keys(parameters).length > 0 ? { parameters } : {}),
    };
  }

  private showError(error: ApiError): void {
    const unmapped: string[] = [];
    for (const [key, messages] of Object.entries(error.fieldErrors)) {
      const controlName = SERVER_FIELDS[key.toLowerCase()];
      const control = controlName ? this.form.controls[controlName] : undefined;
      if (control) {
        // Cleared automatically the next time the user edits the field (validators re-run).
        control.setErrors({ ...control.errors, server: messages.join(' ') });
        control.markAsTouched();
      } else {
        unmapped.push(...messages);
      }
    }

    if (error.status >= 500 && error.traceId) {
      unmapped.push(`Reference: ${error.traceId}`);
    }
    this.error.set({ message: describe(error), details: unmapped });
  }
}

function describe(error: ApiError): string {
  switch (true) {
    case error.status === 0:
      return 'Cannot reach the API. Check that the backend is running, then try again.';
    case error.status === 400 && Object.keys(error.fieldErrors).length > 0:
      return 'The job was not accepted. Fix the highlighted fields.';
    case error.status === 400:
      return error.detail ?? 'The server could not read the request.';
    case error.status === 413:
      return 'The request is too large. Shorten the prompt or the parameters.';
    case error.status === 415:
      return 'The server only accepts JSON requests.';
    case error.status === 429:
      return 'Too many requests. Wait a moment and try again.';
    case error.status >= 500:
      // No idempotency key yet (D9): the job may or may not have been stored.
      return 'The server failed while accepting the job. It may still have been queued, so check before resubmitting.';
    default:
      return error.status > 0
        ? (error.detail ?? `${error.title} (HTTP ${error.status}).`)
        : 'Something went wrong while submitting. Try again.';
  }
}
