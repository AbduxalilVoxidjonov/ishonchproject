import { ArrowUpCircle, Building2, Search, X } from 'lucide-react';
import type { BaseInfo } from '../lib/types';
import { Kbd } from './ui';

export function TopBar({
  selected, onPickBase, onOpenPalette, banner, onInstallUpdate, onDismissBanner,
}: {
  selected: BaseInfo | null;
  onPickBase: () => void;
  onOpenPalette: () => void;
  banner: string | null;
  onInstallUpdate: () => void;
  onDismissBanner: () => void;
}) {
  return (
    <>
      {banner && (
        <div className="flex items-center gap-3 bg-emerald-600 px-5 py-2 text-sm font-medium text-white">
          <ArrowUpCircle className="h-4 w-4 shrink-0" />
          <button onClick={onInstallUpdate} className="truncate text-left underline-offset-2 hover:underline">{banner}</button>
          <button onClick={onDismissBanner} className="ml-auto rounded p-0.5 hover:bg-white/15" title="Yopish"><X className="h-4 w-4" /></button>
        </div>
      )}
      <header className="grid h-14 shrink-0 grid-cols-[1fr_auto_1fr] items-center gap-3 border-b border-slate-200 bg-white px-5 dark:border-slate-800 dark:bg-slate-950">
        <div />
        <button
          onClick={onOpenPalette}
          className="flex h-9 w-[420px] max-w-[46vw] items-center gap-2 rounded-lg border border-slate-200 bg-slate-50 px-3 text-sm text-slate-500 hover:border-slate-300 dark:border-slate-700 dark:bg-slate-900 dark:hover:border-slate-600"
        >
          <Search className="h-4 w-4 shrink-0" />
          <span className="truncate">Qidirish: baza yoki amal…</span>
          <span className="ml-auto flex gap-1 max-md:hidden"><Kbd>Ctrl</Kbd><Kbd>K</Kbd></span>
        </button>

        {/* Joriy baza — yashil belgi: tanlangan; bosilsa bazalar ro'yxati */}
        <button
          onClick={onPickBase}
          className={'flex min-w-0 items-center gap-2 justify-self-end rounded-full border px-3 py-1 text-left text-[13px] font-medium ' +
            (selected
              ? 'border-brand-200 bg-brand-50 text-brand-800 hover:bg-brand-100 dark:border-brand-500/30 dark:bg-brand-500/10 dark:text-brand-200'
              : 'border-slate-200 bg-white text-slate-500 hover:bg-slate-50 dark:border-slate-700 dark:bg-slate-900')}
          title={selected ? `${selected.firm} · ${selected.db} — boshqa bazani tanlash` : 'Bazani tanlash'}
        >
          {selected ? <span className="h-2 w-2 shrink-0 rounded-full bg-brand-500" /> : <Building2 className="h-4 w-4 shrink-0" />}
          <span className="max-w-[260px] truncate">{selected ? selected.firm : 'Baza tanlanmagan'}</span>
        </button>
      </header>
    </>
  );
}
