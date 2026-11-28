import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { StatusTone, StatusView } from '../../features/jobs/data/job-status';

const TONES: Record<StatusTone, string> = {
  neutral: 'bg-slate-100 text-slate-700 ring-slate-300',
  info: 'bg-blue-50 text-blue-700 ring-blue-300',
  warning: 'bg-amber-50 text-amber-800 ring-amber-300',
  success: 'bg-emerald-50 text-emerald-700 ring-emerald-300',
  danger: 'bg-red-50 text-red-700 ring-red-300',
};

@Component({
  selector: 'app-status-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span
      class="inline-flex items-center gap-1.5 rounded-full px-2 py-0.5 text-xs font-medium whitespace-nowrap ring-1 ring-inset"
      [class]="classes()"
    >
      @if (!view().terminal) {
        <span class="size-1.5 animate-pulse rounded-full bg-current"></span>
      }
      {{ view().label }}
    </span>
  `,
})
export class StatusBadge {
  readonly view = input.required<StatusView>();
  protected readonly classes = computed(() => TONES[this.view().tone]);
}
