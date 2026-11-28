import { ChangeDetectionStrategy, Component } from '@angular/core';
import { JobsPage } from './features/jobs/jobs-page';

@Component({
  selector: 'app-root',
  imports: [JobsPage],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="min-h-screen bg-slate-50 text-slate-900">
      <header class="border-b border-slate-200 bg-white">
        <div class="mx-auto max-w-3xl px-4 py-3">
          <h1 class="font-semibold tracking-tight">EvalQueue</h1>
        </div>
      </header>
      <main class="mx-auto max-w-3xl px-4 py-6">
        <app-jobs-page />
      </main>
    </div>
  `,
})
export class App {}
