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
      <header className="flex h-14 shrink-0 items-center gap-3 border-b border-slate-200 bg-white/80 px-5 backdrop-blur dark:border-slate-800 dark:bg-slate-950/80">
        <button
          onClick={onPickBase}
          className="flex min-w-0 items-center gap-2 rounded-lg border border-slate-200 px-3 py-1.5 text-left text-sm hover:bg-slate-50 dark:border-slate-700 dark:hover:bg-slate-800"
          title="Joriy baza — boshqasini tanlash"
        >
          <Building2 className="h-4 w-4 shrink-0 text-brand-600 dark:text-brand-400" />
          {selected ? (
            <span className="min-w-0 truncate">
              <span className="font-medium text-slate-900 dark:text-white">{selected.firm}</span>
              <span className="ml-2 text-slate-500 dark:text-slate-400">{selected.db}</span>
            </span>
          ) : (
            <span className="text-slate-500">Baza tanlanmagan</span>
          )}
        </button>

        <button
          onClick={onOpenPalette}
          className="ml-auto flex h-9 w-72 max-w-[40%] items-center gap-2 rounded-lg border border-slate-200 bg-slate-50 px-3 text-sm text-slate-500 hover:border-slate-300 dark:border-slate-700 dark:bg-slate-900 dark:hover:border-slate-600"
        >
          <Search className="h-4 w-4 shrink-0" />
          <span className="truncate">Baza yoki amal qidirish…</span>
          <span className="ml-auto flex gap-1 max-md:hidden"><Kbd>Ctrl</Kbd><Kbd>K</Kbd></span>
        </button>
      </header>
    </>
  );
}
