import { useEffect, useMemo, useRef, useState } from 'react';
import { Building2, CornerDownLeft, Search } from 'lucide-react';
import { actions, type ActionDef } from '../lib/actions';
import { filterBases } from '../lib/bases';
import type { BaseInfo } from '../lib/types';
import { Kbd, cx } from './ui';

type Item = { kind: 'base'; base: BaseInfo } | { kind: 'action'; action: ActionDef };

/** Ctrl+K: bazani tez topish (Enter — tanlash, Shift+Enter — 1C da ochish) yoki amalni bajarish. */
export function CommandPalette({ bases, selected, onClose, onSelectBase, onOpenBase, onRun }: {
  bases: BaseInfo[];
  selected: BaseInfo | null;
  onClose: () => void;
  onSelectBase: (b: BaseInfo) => void;
  onOpenBase: (b: BaseInfo) => void;
  onRun: (a: ActionDef) => void;
}) {
  const [q, setQ] = useState('');
  const [index, setIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);
  const listRef = useRef<HTMLDivElement>(null);

  useEffect(() => { inputRef.current?.focus(); }, []);

  const items = useMemo<Item[]>(() => {
    const words = q.toLocaleLowerCase('uz').split(/\s+/).filter(Boolean);
    const acts = actions
      .filter((a) => words.every((w) => (a.title + ' ' + a.description).toLocaleLowerCase('uz').includes(w)))
      .map((action) => ({ kind: 'action' as const, action }));
    const found = filterBases(bases, q, null).slice(0, 30).map((base) => ({ kind: 'base' as const, base }));
    return q ? [...found, ...acts] : [...acts, ...found];
  }, [q, bases]);

  useEffect(() => { setIndex(0); }, [q]);
  useEffect(() => {
    listRef.current?.querySelector<HTMLElement>(`[data-index="${index}"]`)?.scrollIntoView({ block: 'nearest' });
  }, [index]);

  const choose = (item: Item, shift: boolean) => {
    onClose();
    if (item.kind === 'base') (shift ? onOpenBase : onSelectBase)(item.base);
    else onRun(item.action);
  };

  return (
    <div className="fixed inset-0 z-50 flex items-start justify-center bg-slate-900/40 pt-[12vh] backdrop-blur-sm" onMouseDown={onClose}>
      <div
        className="w-[min(640px,92vw)] overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-2xl dark:border-slate-700 dark:bg-slate-900"
        onMouseDown={(e) => e.stopPropagation()}
        role="dialog"
        aria-label="Qidirish"
      >
        <div className="flex items-center gap-3 border-b border-slate-200 px-4 dark:border-slate-800">
          <Search className="h-5 w-5 text-slate-400" />
          <input
            ref={inputRef}
            value={q}
            onChange={(e) => setQ(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Escape') onClose();
              else if (e.key === 'ArrowDown') { e.preventDefault(); setIndex((i) => Math.min(items.length - 1, i + 1)); }
              else if (e.key === 'ArrowUp') { e.preventDefault(); setIndex((i) => Math.max(0, i - 1)); }
              else if (e.key === 'Enter' && items[index]) { e.preventDefault(); choose(items[index], e.shiftKey); }
            }}
            placeholder="Firma, INN, baza yoki amal…"
            className="h-14 flex-1 bg-transparent text-base text-slate-900 outline-none placeholder:text-slate-400 dark:text-white"
          />
          <Kbd>Esc</Kbd>
        </div>
        <div ref={listRef} className="max-h-[50vh] overflow-auto p-2">
          {items.length === 0 && <div className="p-6 text-center text-sm text-slate-500">Hech narsa topilmadi</div>}
          {items.map((item, i) => {
            const active = i === index;
            const Icon = item.kind === 'base' ? Building2 : item.action.icon;
            const disabled = item.kind === 'action' && item.action.run.kind === 'base' && !selected;
            return (
              <button
                key={item.kind === 'base' ? 'b' + item.base.id : 'a' + item.action.key}
                data-index={i}
                onMouseMove={() => setIndex(i)}
                onClick={(e) => choose(item, e.shiftKey)}
                className={cx('flex w-full items-center gap-3 rounded-lg px-3 py-2.5 text-left text-sm', active ? 'bg-brand-50 dark:bg-brand-500/15' : '')}
              >
                <Icon className={cx('h-4 w-4 shrink-0', active ? 'text-brand-600 dark:text-brand-300' : 'text-slate-400')} />
                {item.kind === 'base' ? (
                  <span className="min-w-0 flex-1 truncate">
                    <span className="font-medium text-slate-900 dark:text-white">{item.base.firm}</span>
                    <span className="ml-2 text-slate-500">{item.base.db} · {item.base.inn}</span>
                  </span>
                ) : (
                  <span className={cx('min-w-0 flex-1 truncate', disabled ? 'text-slate-400' : 'text-slate-800 dark:text-slate-100')}>
                    {item.action.title}
                    {item.action.run.kind !== 'app' && selected && <span className="ml-2 text-slate-400">— {selected.firm}</span>}
                  </span>
                )}
                {active && <CornerDownLeft className="h-4 w-4 text-slate-400" />}
              </button>
            );
          })}
        </div>
        <div className="flex gap-4 border-t border-slate-200 px-4 py-2 text-xs text-slate-500 dark:border-slate-800">
          <span><Kbd>↑</Kbd> <Kbd>↓</Kbd> tanlash</span>
          <span><Kbd>Enter</Kbd> bazani tanlash / amal</span>
          <span><Kbd>Shift</Kbd>+<Kbd>Enter</Kbd> 1C da ochish</span>
        </div>
      </div>
    </div>
  );
}
