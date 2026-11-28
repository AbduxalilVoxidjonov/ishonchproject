import { ChevronRight, PenLine } from 'lucide-react';
import type { ActionDef } from '../lib/actions';
import type { BaseInfo } from '../lib/types';
import { cx } from './ui';

/** Katta karta: modul sahifalarida. */
export function ActionCard({ action, selected, onRun }: { action: ActionDef; selected: BaseInfo | null; onRun: (a: ActionDef) => void }) {
  const Icon = action.icon;
  const blocked = action.run.kind === 'base' && !selected;
  const scope =
    action.run.kind === 'app' ? 'Barcha bazalar uchun'
      : selected ? `${selected.firm} · ${selected.db}`
        : action.run.kind === 'baseOptional' ? 'Umumiy (baza tanlanmagan)' : 'Avval bazani tanlang';

  return (
    <button
      onClick={() => onRun(action)}
      className={cx(
        'group flex flex-col rounded-xl border bg-white p-4 text-left shadow-card transition-all dark:bg-slate-900',
        'border-slate-200 hover:-translate-y-0.5 hover:border-brand-300 hover:shadow-md dark:border-slate-800 dark:hover:border-brand-500/60',
        'focus-visible:outline focus-visible:outline-2 focus-visible:outline-brand-500',
      )}
    >
      <div className="flex items-start gap-3">
        <div className="grid h-10 w-10 shrink-0 place-items-center rounded-lg bg-brand-50 text-brand-600 dark:bg-brand-500/15 dark:text-brand-300">
          <Icon className="h-5 w-5" aria-hidden />
        </div>
        <div className="min-w-0 flex-1">
          <div className="flex items-center gap-2 font-semibold text-slate-900 dark:text-white">
            {action.title}
            {action.writes && (
              <span title="1C ga yozadi yoki haqiqiy chek yaratadi" className="text-amber-500"><PenLine className="h-3.5 w-3.5" /></span>
            )}
          </div>
          <p className="mt-1 text-sm leading-snug text-slate-500 dark:text-slate-400">{action.description}</p>
        </div>
        <ChevronRight className="h-4 w-4 shrink-0 text-slate-300 transition-transform group-hover:translate-x-0.5 group-hover:text-brand-500" />
      </div>
      <div className={cx('mt-3 truncate border-t border-slate-100 pt-2 text-xs dark:border-slate-800', blocked ? 'text-amber-600 dark:text-amber-400' : 'text-slate-400')}>
        {scope}
      </div>
    </button>
  );
}

/** Ixcham qator: bazalar sahifasining o'ng panelida. */
export function ActionRow({ action, disabled, onRun }: { action: ActionDef; disabled: boolean; onRun: (a: ActionDef) => void }) {
  const Icon = action.icon;
  if (action.primary) {
    return (
      <button
        onClick={() => onRun(action)}
        disabled={disabled}
        className="flex h-11 w-full items-center gap-3 rounded-lg bg-brand-600 px-4 text-sm font-semibold text-white shadow-sm transition-colors hover:bg-brand-700 disabled:cursor-not-allowed disabled:bg-brand-300 dark:disabled:bg-brand-900 dark:disabled:text-brand-300"
      >
        <Icon className="h-4 w-4" /> {action.title}
        <span className="ml-auto text-xs font-normal text-brand-100">Enter</span>
      </button>
    );
  }
  return (
    <button
      onClick={() => onRun(action)}
      disabled={disabled}
      className="flex h-10 w-full items-center gap-3 rounded-lg px-3 text-sm font-medium text-slate-700 transition-colors hover:bg-slate-100 disabled:cursor-not-allowed disabled:text-slate-400 dark:text-slate-200 dark:hover:bg-slate-800 dark:disabled:text-slate-600"
    >
      <Icon className="h-4 w-4 shrink-0 text-slate-400" /> <span className="truncate">{action.title}</span>
      {action.writes && <PenLine className="ml-auto h-3.5 w-3.5 shrink-0 text-amber-500" />}
    </button>
  );
}
