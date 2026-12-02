import { PenLine } from 'lucide-react';
import type { ActionDef } from '../lib/actions';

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
      className={`flex w-full items-center gap-3 rounded-lg px-3 text-left text-sm font-medium text-slate-700 transition-colors hover:bg-slate-100 disabled:cursor-not-allowed disabled:text-slate-400 dark:text-slate-200 dark:hover:bg-slate-800 dark:disabled:text-slate-600 ${action.subtitle ? 'min-h-10 py-1.5' : 'h-10'}`}
    >
      <Icon className="h-4 w-4 shrink-0 text-slate-400" />
      {action.subtitle ? (
        <span className="min-w-0 leading-tight">
          <span className="block truncate">{action.title}</span>
          <span className="block truncate text-xs font-normal text-slate-500 dark:text-slate-400">{action.subtitle}</span>
        </span>
      ) : (
        <span className="truncate">{action.title}</span>
      )}
      {action.writes && <PenLine className="ml-auto h-3.5 w-3.5 shrink-0 text-amber-500" />}
    </button>
  );
}
