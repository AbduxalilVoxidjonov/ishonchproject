import { CheckCircle2, Info, XCircle } from 'lucide-react';
import { cx } from './ui';

export type Tone = 'info' | 'success' | 'error';
export interface Toast { id: number; text: string; tone: Tone }

export function Toasts({ items }: { items: Toast[] }) {
  return (
    <div className="pointer-events-none fixed bottom-4 right-4 z-[60] flex w-[min(380px,90vw)] flex-col gap-2" aria-live="polite">
      {items.map((t) => {
        const Icon = t.tone === 'success' ? CheckCircle2 : t.tone === 'error' ? XCircle : Info;
        return (
          <div
            key={t.id}
            className={cx(
              'pointer-events-auto flex items-start gap-3 rounded-xl border px-4 py-3 text-sm shadow-lg',
              t.tone === 'error'
                ? 'border-red-200 bg-red-50 text-red-800 dark:border-red-500/30 dark:bg-red-950 dark:text-red-200'
                : 'border-slate-200 bg-white text-slate-700 dark:border-slate-700 dark:bg-slate-900 dark:text-slate-200',
            )}
          >
            <Icon className={cx('mt-0.5 h-4 w-4 shrink-0', t.tone === 'success' ? 'text-emerald-500' : t.tone === 'error' ? 'text-red-500' : 'text-brand-500')} />
            <span>{t.text}</span>
          </div>
        );
      })}
    </div>
  );
}
