import { useEffect, useMemo, useState } from 'react';
import { Check, Database, Search, Settings2, X, type LucideIcon } from 'lucide-react';
import type { BaseInfo } from '../lib/types';
import { CONNECTED_EVENT, readConnected } from '../lib/connectedBases';
import { cx } from './ui';

/** Sozlamalarda ulangan bazalar (ro'yxat o'zgarsa — yangilanadi). */
function useConnectedBases(bases: BaseInfo[]) {
  const [ids, setIds] = useState<number[]>(readConnected);
  useEffect(() => {
    const update = () => setIds(readConnected());
    window.addEventListener(CONNECTED_EVENT, update);
    return () => window.removeEventListener(CONNECTED_EVENT, update);
  }, []);
  return useMemo(() => ids.map((id) => bases.find((b) => b.id === id)).filter((b): b is BaseInfo => !!b), [ids, bases]);
}

/** Ulangan bazalar ro'yxati (qidiruv bilan) — dialog va tepadagi ro'yxat ikkalasi ham shuni ko'rsatadi. */
function ConnectedBaseList({ bases, selected, onPick, onOpenSettings, big = false }: {
  bases: BaseInfo[];
  selected: BaseInfo | null;
  onPick: (b: BaseInfo) => void;
  onOpenSettings: () => void;
  big?: boolean;
}) {
  const connected = useConnectedBases(bases);
  const [q, setQ] = useState('');
  const shown = useMemo(() => {
    const t = q.trim().toLocaleLowerCase('uz');
    return t ? connected.filter((b) => [b.firm, b.db, b.inn].some((v) => v.toLocaleLowerCase('uz').includes(t))) : connected;
  }, [connected, q]);

  if (connected.length === 0) {
    return (
      <div className="px-4 py-8 text-center">
        <Database className="mx-auto mb-2 h-7 w-7 text-slate-300" />
        <p className="text-sm text-slate-600 dark:text-slate-300">Hali ulangan baza yo'q.</p>
        <p className="mt-1 text-xs text-slate-500">Avval Sozlamalar → 1C bazalari da bazani ulang.</p>
        <button onClick={onOpenSettings}
          className="mt-4 inline-flex items-center gap-2 rounded-lg bg-brand-600 px-3 py-2 text-sm font-medium text-white hover:bg-brand-700">
          <Settings2 className="h-4 w-4" /> Sozlamalarda baza ulash
        </button>
      </div>
    );
  }

  return (
    <>
      {connected.length > 6 && (
        <div className="relative border-b border-slate-100 p-2 dark:border-slate-800">
          <Search className="pointer-events-none absolute left-4 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
          <input autoFocus value={q} onChange={(e) => setQ(e.target.value)} placeholder="Firma, baza, STIR…"
            onKeyDown={(e) => { if (e.key === 'Enter' && shown[0]) onPick(shown[0]); }}
            className="h-9 w-full rounded-lg border border-slate-200 bg-white pl-8 pr-2 text-sm outline-none focus:border-brand-400 dark:border-slate-700 dark:bg-slate-900 dark:text-white" />
        </div>
      )}
      <div className={cx('overflow-y-auto p-1.5', big ? 'max-h-[50vh]' : 'max-h-80')}>
        {shown.length === 0 && <p className="px-3 py-5 text-center text-sm text-slate-500">Mos baza topilmadi.</p>}
        {shown.map((b) => {
          const on = selected?.id === b.id;
          return (
            <button key={b.id} role="option" aria-selected={on} onClick={() => onPick(b)}
              className={cx('flex w-full items-center gap-3 rounded-lg text-left', big ? 'px-3 py-2.5' : 'px-2.5 py-2',
                on ? 'bg-brand-50 ring-1 ring-brand-200 dark:bg-brand-500/10 dark:ring-brand-500/30' : 'hover:bg-slate-50 dark:hover:bg-slate-800')}>
              <span className={cx('grid shrink-0 place-items-center rounded-lg text-[11px] font-bold', big ? 'h-9 w-9' : 'h-7 w-7',
                on ? 'bg-brand-600 text-white' : 'bg-slate-100 text-slate-500 dark:bg-slate-800 dark:text-slate-300')}>1C</span>
              <span className="min-w-0 flex-1">
                <span className="block truncate text-sm font-medium text-slate-900 dark:text-white">{b.firm}</span>
                <span className="block truncate text-xs text-slate-500">{b.db}{b.inn ? ` · STIR ${b.inn}` : ''}</span>
              </span>
              {on && <Check className="h-4 w-4 shrink-0 text-brand-600" />}
            </button>
          );
        })}
      </div>
      <button onClick={onOpenSettings}
        className="flex w-full items-center gap-2 border-t border-slate-100 px-4 py-2.5 text-left text-sm font-medium text-brand-700 hover:bg-slate-50 dark:border-slate-800 dark:text-brand-300 dark:hover:bg-slate-800">
        <Settings2 className="h-4 w-4" /> Sozlamalarda baza ulash
      </button>
    </>
  );
}

/**
 * Yo'nalish bosilganda o'rtada ochiladigan oyna: «Qaysi baza bilan ishlaysiz?». Baza tanlangach yo'nalish ochiladi — ichidagi
 * hamma hisobot va vositalar shu bazaga tegishli bo'ladi.
 */
export function BasePickerDialog({ title, icon: Icon, bases, selected, onPick, onOpenSettings, onCancel }: {
  title: string;
  icon: LucideIcon;
  bases: BaseInfo[];
  selected: BaseInfo | null;
  onPick: (b: BaseInfo) => void;
  onOpenSettings: () => void;
  onCancel: () => void;
}) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') onCancel(); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onCancel]);
  return (
    <div className="fixed inset-0 z-50 grid place-items-center bg-slate-900/40 p-4 backdrop-blur-sm" onMouseDown={onCancel}>
      <div role="dialog" aria-modal="true" aria-label={`${title}: bazani tanlang`} onMouseDown={(e) => e.stopPropagation()}
        className="w-[min(460px,95vw)] overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-2xl dark:border-slate-700 dark:bg-slate-900">
        <div className="flex items-start gap-3 bg-side px-5 py-4 text-white">
          <div className="grid h-10 w-10 shrink-0 place-items-center rounded-xl bg-brand-500"><Icon className="h-5 w-5" /></div>
          <div className="min-w-0 flex-1">
            <div className="text-xs text-side-muted">{title}</div>
            <h2 className="font-semibold">Qaysi baza bilan ishlaysiz?</h2>
          </div>
          <button onClick={onCancel} title="Yopish (Esc)" className="rounded-lg p-1.5 text-side-muted hover:bg-side-hover hover:text-white"><X className="h-4 w-4" /></button>
        </div>
        <div role="listbox">
          <ConnectedBaseList bases={bases} selected={selected} onPick={onPick} onOpenSettings={onOpenSettings} big />
        </div>
      </div>
    </div>
  );
}
