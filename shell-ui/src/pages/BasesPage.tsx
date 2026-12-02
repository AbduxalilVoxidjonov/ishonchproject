import { useEffect, useMemo, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react';
import { Copy, FileText, Filter, RefreshCw, Search, Star, X } from 'lucide-react';
import { actions, baseActionsIn, groups, type ActionDef } from '../lib/actions';
import { columnNames, columnValue, filterBases, initials } from '../lib/bases';
import type { BaseInfo, ColumnFilter, FilterColumn } from '../lib/types';
import { ActionRow } from '../components/ActionCard';
import { Button, Card, Kbd, cx } from '../components/ui';

// Keng ekranda (2xl) INN va buxgalter alohida ustunda; torroqda — firma nomi ostida ikkinchi qatorda.
const columns: { key: FilterColumn; className: string }[] = [
  { key: 'no', className: 'w-20' },
  { key: 'firm', className: '' },
  { key: 'inn', className: 'w-32 max-2xl:hidden' },
  { key: 'accountant', className: 'w-48 max-2xl:hidden' },
  { key: 'db', className: 'w-28' },
];

interface Menu { x: number; y: number; base: BaseInfo; column: FilterColumn; value: string }

export function BasesPage({
  bases, selected, query, setQuery, filter, setFilter, onSelect, onClearSelection, onRun, onTogglePin, onReload, onOpenFile, onCopy,
}: {
  bases: BaseInfo[];
  selected: BaseInfo | null;
  query: string;
  setQuery: (q: string) => void;
  filter: ColumnFilter | null;
  setFilter: (f: ColumnFilter | null) => void;
  onSelect: (b: BaseInfo) => void;
  /** Qatordan tashqariga (bo'sh joy, sarlavha, pastki qator) bosilganda — tanlov bekor qilinadi. */
  onClearSelection: () => void;
  onRun: (a: ActionDef, base?: BaseInfo) => void;
  onTogglePin: (b: BaseInfo) => void;
  onReload: () => void;
  onOpenFile: () => void;
  onCopy: (text: string) => void;
}) {
  const shown = useMemo(() => filterBases(bases, query, filter), [bases, query, filter]);
  const searchRef = useRef<HTMLInputElement>(null);
  const tableRef = useRef<HTMLDivElement>(null);
  const [menu, setMenu] = useState<Menu | null>(null);

  useEffect(() => { searchRef.current?.focus(); }, []);
  useEffect(() => {
    if (!menu) return;
    const close = () => setMenu(null);
    const onKey = (e: globalThis.KeyboardEvent) => { if (e.key === 'Escape') { e.stopPropagation(); close(); } };
    window.addEventListener('click', close);
    window.addEventListener('blur', close);
    window.addEventListener('keydown', onKey, true);
    return () => {
      window.removeEventListener('click', close);
      window.removeEventListener('blur', close);
      window.removeEventListener('keydown', onKey, true);
    };
  }, [menu]);

  // Tanlangan qator ko'rinib tursin
  useEffect(() => {
    if (!selected) return;
    tableRef.current?.querySelector<HTMLElement>(`[data-id="${selected.id}"]`)?.scrollIntoView({ block: 'nearest' });
  }, [selected]);

  const openOneC = actions.find((a) => a.key === 'oneC')!;

  const move = (delta: number) => {
    if (shown.length === 0) return;
    const i = selected ? shown.findIndex((b) => b.id === selected.id) : -1;
    onSelect(shown[Math.max(0, Math.min(shown.length - 1, i < 0 ? 0 : i + delta))]);
  };

  const onSearchKey = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Escape') { setQuery(''); setFilter(null); }
    else if ((e.key === 'ArrowDown' || e.key === 'Enter') && shown.length > 0) {
      e.preventDefault();
      if (!selected || !shown.some((b) => b.id === selected.id)) onSelect(shown[0]);
      tableRef.current?.focus();
    }
  };

  const onTableKey = (e: KeyboardEvent<HTMLDivElement>) => {
    if (e.key === 'ArrowDown') { e.preventDefault(); move(1); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); move(-1); }
    else if (e.key === 'PageDown') { e.preventDefault(); move(10); }
    else if (e.key === 'PageUp') { e.preventDefault(); move(-10); }
    else if (e.key === 'Enter' && selected) { e.preventDefault(); onRun(openOneC, selected); }
    else if (e.key.toLowerCase() === 'p' && e.ctrlKey && selected) { e.preventDefault(); onTogglePin(selected); }
    else if (e.key === 'Escape') { searchRef.current?.focus(); }
    else if (e.key.length === 1 && !e.ctrlKey && !e.altKey) { searchRef.current?.focus(); }
  };

  const onCellClick = (e: MouseEvent, b: BaseInfo, column: FilterColumn) => {
    onSelect(b);
    if (e.ctrlKey) {
      const value = columnValue(b, column);
      if (value) setFilter({ column, value });
    }
  };

  const onContext = (e: MouseEvent, b: BaseInfo, column: FilterColumn) => {
    e.preventDefault();
    onSelect(b);
    setMenu({ x: Math.min(e.clientX, window.innerWidth - 270), y: Math.min(e.clientY, window.innerHeight - 260), base: b, column, value: columnValue(b, column) });
  };

  /*
   * Oynaning istalgan joyiga (menyu, tepa panel, jadval sarlavhasi, bo'sh joylar…) bosilsa — tanlov yo'qoladi. Faqat biror
   * vazifa bajaradigan joylar (baza qatori, tugma, maydon, havola, menyu, dialog) tanlovni saqlaydi.
   */
  const clearRef = useRef(onClearSelection);
  clearRef.current = onClearSelection;
  useEffect(() => {
    const onDocClick = (e: globalThis.MouseEvent) => {
      const t = e.target as Element | null;
      if (!t || !t.isConnected) return;
      if (t.closest('tr[data-id], button, input, select, textarea, a, label, [role="menu"], [role="dialog"], [data-keep-selection]')) return;
      clearRef.current();
    };
    document.addEventListener('click', onDocClick);
    return () => document.removeEventListener('click', onDocClick);
  }, []);

  return (
    <div className="flex h-full min-h-0 gap-5">
      {/* Chap: qidiruv va jadval */}
      <div className="flex min-w-0 flex-1 flex-col">
        <div className="mb-3 flex items-center gap-3">
          <div className="relative flex-1">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
            <input
              ref={searchRef}
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              onKeyDown={onSearchKey}
              placeholder="Firma, INN, buxgalter yoki baza…"
              title="Bir nechta so'z yozilsa — hammasi mos kelishi kerak. Esc — tozalash, ↓ yoki Enter — ro'yxatga o'tish."
              className="h-11 w-full rounded-xl border border-slate-200 bg-white pl-10 pr-10 text-[15px] text-slate-900 shadow-card outline-none placeholder:text-slate-400 focus:border-brand-400 focus:ring-4 focus:ring-brand-100 dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:focus:ring-brand-500/20"
            />
            {query && (
              <button onClick={() => { setQuery(''); searchRef.current?.focus(); }} className="absolute right-3 top-1/2 -translate-y-1/2 rounded p-0.5 text-slate-400 hover:text-slate-700" title="Tozalash (Esc)">
                <X className="h-4 w-4" />
              </button>
            )}
          </div>
        </div>

        {filter && (
          <div className="mb-3 flex items-center gap-2">
            <span className="inline-flex items-center gap-1.5 rounded-full bg-brand-50 px-3 py-1 text-sm text-brand-700 dark:bg-brand-500/15 dark:text-brand-300">
              <Filter className="h-3.5 w-3.5" /> {columnNames[filter.column]}: <b className="font-semibold">{filter.value}</b>
              <button onClick={() => setFilter(null)} className="ml-1 rounded-full p-0.5 hover:bg-brand-100 dark:hover:bg-brand-500/25" title="Filtrni olib tashlash">
                <X className="h-3.5 w-3.5" />
              </button>
            </span>
          </div>
        )}

        <Card className="flex min-h-0 flex-1 flex-col overflow-hidden">
          <div
            ref={tableRef}
            tabIndex={0}
            onKeyDown={onTableKey}
            role="grid"
            aria-label="Bazalar"
            className="min-h-0 flex-1 overflow-auto outline-none"
          >
            <table className="w-full table-fixed border-collapse text-sm">
              <thead className="sticky top-0 z-10 bg-slate-50 text-left text-xs font-semibold uppercase tracking-wide text-slate-500 dark:bg-slate-900 dark:text-slate-400">
                <tr>
                  {columns.map((c) => (
                    <th key={c.key} className={cx('border-b border-slate-200 px-3 py-2.5 dark:border-slate-800', c.className)}>{columnNames[c.key]}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {shown.map((b) => {
                  const isSel = selected?.id === b.id;
                  const pinned = b.pinOrder !== null;
                  return (
                    <tr
                      key={b.id}
                      data-id={b.id}
                      aria-selected={isSel}
                      onDoubleClick={() => onRun(openOneC, b)}
                      className={cx(
                        // scroll-mt: tanlangan qatorga aylantirilganda u yopishqoq sarlavha ostida qolmasin
                        'cursor-default scroll-mt-11 border-b border-slate-100 dark:border-slate-800/70',
                        isSel
                          // Tanlangan baza aniq ko'rinsin: to'qroq yashil fon va chapda yashil chiziq (yulduzli sariq qatorlardan ajralsin)
                          ? 'bg-emerald-200/80 shadow-[inset_4px_0_0_#16a34a] dark:bg-emerald-500/30'
                          : pinned ? 'bg-amber-50/60 hover:bg-amber-50 dark:bg-amber-500/5 dark:hover:bg-amber-500/10'
                            : 'hover:bg-slate-50 dark:hover:bg-slate-800/50',
                      )}
                    >
                      <td className="px-3 py-2" onClick={(e) => onCellClick(e, b, 'no')} onContextMenu={(e) => onContext(e, b, 'no')}>
                        <span className="flex items-center gap-2">
                          <button
                            onClick={(e) => { e.stopPropagation(); onTogglePin(b); }}
                            title={pinned ? 'Qadashni olib tashlash (Ctrl+P)' : 'Tepaga qadash (Ctrl+P)'}
                            className={cx('rounded p-0.5', pinned ? 'text-amber-500' : 'text-slate-300 hover:text-amber-500 dark:text-slate-600')}
                          >
                            <Star className="h-4 w-4" fill={pinned ? 'currentColor' : 'none'} />
                          </button>
                          <span className="tabular-nums text-slate-500">{b.no ?? ''}</span>
                        </span>
                      </td>
                      <td className="px-3 py-2" onClick={(e) => onCellClick(e, b, 'firm')} onContextMenu={(e) => onContext(e, b, 'firm')}>
                        <div className="truncate font-medium text-slate-900 dark:text-white" title={b.firm}>{b.firm}</div>
                        {(b.accountant || b.inn) && (
                          <div className="truncate text-xs text-slate-500 dark:text-slate-400 2xl:hidden">
                            <span onClick={(e) => { e.stopPropagation(); onCellClick(e, b, 'accountant'); }}
                              onContextMenu={(e) => { e.stopPropagation(); onContext(e, b, 'accountant'); }}>{b.accountant}</span>
                            {b.accountant && b.inn && <span className="mx-1.5 text-slate-300 dark:text-slate-600">·</span>}
                            <span className="tabular-nums" onClick={(e) => { e.stopPropagation(); onCellClick(e, b, 'inn'); }}
                              onContextMenu={(e) => { e.stopPropagation(); onContext(e, b, 'inn'); }}>{b.inn}</span>
                          </div>
                        )}
                      </td>
                      <td className="px-3 py-2 tabular-nums text-slate-600 dark:text-slate-300 max-2xl:hidden"
                        onClick={(e) => onCellClick(e, b, 'inn')} onContextMenu={(e) => onContext(e, b, 'inn')}>{b.inn}</td>
                      <td className="truncate px-3 py-2 text-slate-600 dark:text-slate-300 max-2xl:hidden"
                        onClick={(e) => onCellClick(e, b, 'accountant')} onContextMenu={(e) => onContext(e, b, 'accountant')}>{b.accountant}</td>
                      <td className="truncate px-3 py-2 text-slate-500 dark:text-slate-400"
                        onClick={(e) => onCellClick(e, b, 'db')} onContextMenu={(e) => onContext(e, b, 'db')}>{b.db}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
            {shown.length === 0 && (
              <div className="p-10 text-center text-sm text-slate-500">
                Hech narsa topilmadi.{' '}
                <button className="text-brand-600 hover:underline" onClick={() => { setQuery(''); setFilter(null); }}>Qidiruvni tozalash</button>
              </div>
            )}
          </div>
          <div className="flex items-center gap-2 border-t border-slate-200 px-3 py-2 text-xs text-slate-500 dark:border-slate-800">
            <span>Topildi: <b className="text-slate-700 dark:text-slate-200">{shown.length}</b> / {bases.length}</span>
            <span className="ml-3 flex items-center gap-1 whitespace-nowrap max-xl:hidden"><Kbd>Ctrl</Kbd>+bosish — shu qiymat bo'yicha filtr</span>
            <span className="ml-auto flex shrink-0 gap-1 whitespace-nowrap">
              <Button variant="ghost" icon={RefreshCw} onClick={onReload} className="h-7 px-2 text-xs">Qayta yuklash</Button>
              <Button variant="ghost" icon={FileText} onClick={onOpenFile} className="h-7 px-2 text-xs">Ro'yxat fayli</Button>
            </span>
          </div>
        </Card>
      </div>

      {/* O'ng: tanlangan baza va amallar */}
      <div className="flex w-72 shrink-0 flex-col gap-4 max-md:hidden xl:w-80">
        <Card className="p-4">
          {selected ? (
            <>
              <div className="flex items-start gap-3">
                <div className="grid h-11 w-11 shrink-0 place-items-center rounded-xl bg-gradient-to-br from-brand-500 to-brand-800 text-sm font-bold text-white">
                  {initials(selected.firm)}
                </div>
                <div className="min-w-0">
                  <div className="font-semibold leading-tight text-slate-900 dark:text-white">{selected.firm}</div>
                  <div className="mt-0.5 text-xs text-slate-500">{selected.sector || 'Baza'} · {selected.db}</div>
                </div>
              </div>
              <dl className="mt-4 grid grid-cols-[auto,1fr] gap-x-3 gap-y-1.5 text-sm">
                <dt className="text-slate-400">INN</dt>
                <dd className="flex items-center gap-1 tabular-nums text-slate-700 dark:text-slate-200">
                  {selected.inn || '—'}
                  {selected.inn && (
                    <button onClick={() => onCopy(selected.inn)} className="rounded p-0.5 text-slate-300 hover:text-slate-600" title="Nusxalash"><Copy className="h-3.5 w-3.5" /></button>
                  )}
                </dd>
                <dt className="text-slate-400">Buxgalter</dt>
                <dd className="truncate text-slate-700 dark:text-slate-200">{selected.accountant || '—'}</dd>
                <dt className="text-slate-400">Manzil</dt>
                <dd className="truncate text-slate-500" title={selected.url}>{selected.url}</dd>
              </dl>
            </>
          ) : (
            <p className="text-sm text-slate-500">
              Ro'yxatdan bazani tanlang yoki ikki marta bosing. Raqam yonidagi <Star className="inline h-3.5 w-3.5" /> — bazani tepaga qadaydi.
            </p>
          )}
        </Card>

        <Card className="flex min-h-0 flex-col overflow-auto p-2">
          {groups.filter((g) => baseActionsIn(g.id).length > 0).map((g, i) => (
            <section key={g.id} className={i > 0 ? 'mt-2 border-t border-slate-100 pt-2 dark:border-slate-800' : ''}>
              {g.id !== 'main' && (
                <h3 className="px-3 pb-1 pt-1 text-[11px] font-semibold uppercase tracking-wider text-slate-400">{g.title}</h3>
              )}
              <div className="flex flex-col gap-0.5">
                {baseActionsIn(g.id).map((a) => (
                  <ActionRow key={a.key} action={a} disabled={a.run.kind === 'base' && !selected} onRun={(x) => onRun(x)} />
                ))}
              </div>
            </section>
          ))}
        </Card>
      </div>

      {menu && (
        <div
          role="menu"
          style={{ left: menu.x, top: menu.y }}
          className="fixed z-50 w-64 overflow-hidden rounded-xl border border-slate-200 bg-white py-1 text-sm shadow-xl dark:border-slate-700 dark:bg-slate-900"
          onClick={(e) => e.stopPropagation()}
        >
          {[
            { label: menu.base.pinOrder !== null ? '☆ Qadashni olib tashlash' : '★ Tepaga qadash', run: () => onTogglePin(menu.base) },
            { label: `«${menu.value}» bo'yicha filtr (${columnNames[menu.column]})`, run: () => setFilter({ column: menu.column, value: menu.value }), disabled: !menu.value },
            { label: 'Qidiruv maydoniga qo\'yish', run: () => { setQuery(menu.value); searchRef.current?.focus(); }, disabled: !menu.value },
            { label: 'Nusxalash', run: () => onCopy(menu.value), disabled: !menu.value },
            { label: 'Filtr va qidiruvni tozalash', run: () => { setQuery(''); setFilter(null); }, disabled: !query && !filter },
          ].map((m, i) => (
            <button
              key={i}
              role="menuitem"
              disabled={m.disabled}
              onClick={() => { m.run(); setMenu(null); }}
              className="block w-full truncate px-3 py-2 text-left text-slate-700 hover:bg-slate-100 disabled:text-slate-300 dark:text-slate-200 dark:hover:bg-slate-800 dark:disabled:text-slate-600"
            >
              {m.label}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
