import { useCallback, useEffect, useMemo, useState } from 'react';
import { Ban, ClipboardCopy, Search, Trash2 } from 'lucide-react';
import { bridge } from '../lib/bridge';
import { formatDate } from '../lib/format';
import type { UnsellableCode } from '../lib/types';
import { Button, Card, PageHeader, cx } from '../components/ui';
import { ConfirmDialog } from '../components/ConfirmDialog';

interface Group { key: string; firm: string; inn: string; warehouse: string; name: string; codes: UnsellableCode[] }

const fmtTime = (t: string) => `${formatDate(t.slice(0, 10))} ${t.slice(11, 16)}`;

/** Barcha bazalardan yig'ilgan, my.soliq.uz rad etgan markirovka kodlari (Marking/UnsellableStore). */
export function UnsellablePage({ onCopy, onNotify }: { onCopy: (text: string) => void; onNotify: (text: string, tone: 'success' | 'error') => void }) {
  const [all, setAll] = useState<UnsellableCode[]>([]);
  const [firm, setFirm] = useState('');
  const [query, setQuery] = useState('');
  const [selected, setSelected] = useState<string | null>(null);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [confirm, setConfirm] = useState<UnsellableCode[] | null>(null);

  const load = useCallback(() => {
    bridge.call<UnsellableCode[]>('unsellable.list').then(setAll).catch((e) => onNotify(e instanceof Error ? e.message : String(e), 'error'));
  }, [onNotify]);
  useEffect(() => { load(); return bridge.on('unsellable.changed', load); }, [load]);

  const firms = useMemo(() => [...new Set(all.map((c) => c.firm).filter(Boolean))].sort((a, b) => a.localeCompare(b, 'uz')), [all]);

  const groups = useMemo<Group[]>(() => {
    const f = firm.trim().toLocaleLowerCase('uz');
    const q = query.trim().toLocaleLowerCase('uz');
    const map = new Map<string, Group>();
    for (const c of all) {
      if (f && !c.firm.toLocaleLowerCase('uz').includes(f) && !c.inn.includes(f)) continue;
      if (q && ![c.firm, c.inn, c.warehouse, c.name, c.product, c.code, c.db].some((v) => v.toLocaleLowerCase('uz').includes(q))) continue;
      const key = [c.firm, c.inn, c.warehouse, c.name].join('|');
      if (!map.has(key)) map.set(key, { key, firm: c.firm, inn: c.inn, warehouse: c.warehouse, name: c.name, codes: [] });
      map.get(key)!.codes.push(c);
    }
    return [...map.values()]
      .map((g) => ({ ...g, codes: g.codes.sort((a, b) => b.time.localeCompare(a.time)) }))
      .sort((a, b) => a.firm.localeCompare(b.firm, 'uz') || a.warehouse.localeCompare(b.warehouse, 'uz') || a.name.localeCompare(b.name, 'uz'));
  }, [all, firm, query]);

  const group = groups.find((g) => g.key === selected) ?? null;
  useEffect(() => { setPicked(new Set()); }, [selected]);

  const codeKey = (c: UnsellableCode) => `${c.inn}|${c.db}|${c.code}`;
  const chosen = group ? (picked.size > 0 ? group.codes.filter((c) => picked.has(codeKey(c))) : group.codes) : [];
  const total = groups.reduce((s, g) => s + g.codes.length, 0);

  const remove = async (list: UnsellableCode[]) => {
    try {
      await bridge.call('unsellable.remove', { items: list.map((c) => ({ inn: c.inn, db: c.db, code: c.code })) });
      onNotify(`${list.length} ta kod o'chirildi`, 'success');
      setPicked(new Set());
      load();
    } catch (e) { onNotify(e instanceof Error ? e.message : String(e), 'error'); }
  };

  return (
    <div className="mx-auto flex h-full max-w-6xl flex-col">
      <PageHeader title="Sotib bo'lmaydigan markirovkalar" subtitle="Barcha bazalardan: my.soliq.uz rad etgan kodlar (sotilgan, boshqa STIR, topilmadi)" />
      <div className="mb-3 flex flex-wrap items-center gap-3">
        <input list="unsellable-firms" value={firm} onChange={(e) => setFirm(e.target.value)} placeholder="Firma yoki INN (barchasi)"
          className="h-9 w-72 rounded-lg border border-slate-200 bg-white px-3 text-sm outline-none focus:border-brand-400 dark:border-slate-700 dark:bg-slate-900 dark:text-white" />
        <datalist id="unsellable-firms">{firms.map((f) => <option key={f} value={f} />)}</datalist>
        <div className="relative">
          <Search className="pointer-events-none absolute left-2.5 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
          <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Sklad, mahsulot yoki kod"
            className="h-9 w-72 rounded-lg border border-slate-200 bg-white pl-8 pr-3 text-sm outline-none focus:border-brand-400 dark:border-slate-700 dark:bg-slate-900 dark:text-white" />
        </div>
        <span className="text-sm text-slate-500">Jami: <b>{total}</b> ta kod, {groups.length} ta mahsulot (ro'yxatda {all.length} ta)</span>
      </div>

      <div className="grid min-h-0 flex-1 grid-rows-[3fr_2fr] gap-3">
        <Card className="min-h-0 overflow-auto">
          <table className="w-full border-collapse text-sm">
            <thead className="sticky top-0 bg-slate-50 text-left text-xs font-semibold text-slate-500 dark:bg-slate-900 dark:text-slate-400">
              <tr>{['Firma', 'Sklad', 'Mahsulot nomi', 'Soni', 'Oxirgi'].map((h) => <th key={h} className="border-b border-slate-200 px-3 py-2 dark:border-slate-800">{h}</th>)}</tr>
            </thead>
            <tbody>
              {groups.map((g) => (
                <tr key={g.key} onClick={() => setSelected(g.key)} aria-selected={g.key === selected}
                  className={cx('cursor-default border-b border-slate-100 dark:border-slate-800/70', g.key === selected ? 'bg-brand-50 dark:bg-brand-500/15' : 'hover:bg-slate-50 dark:hover:bg-slate-800/50')}>
                  <td className="px-3 py-2 font-medium text-slate-900 dark:text-white">{g.firm}</td>
                  <td className="px-3 py-2 text-slate-600 dark:text-slate-300">{g.warehouse}</td>
                  <td className="px-3 py-2 text-slate-700 dark:text-slate-200">{g.name}</td>
                  <td className="px-3 py-2 text-right tabular-nums">{g.codes.length}</td>
                  <td className="whitespace-nowrap px-3 py-2 text-slate-500">{fmtTime(g.codes[0].time)}</td>
                </tr>
              ))}
              {groups.length === 0 && (
                <tr><td colSpan={5} className="p-10 text-center text-slate-500"><Ban className="mx-auto mb-2 h-6 w-6 text-slate-300" />Sotib bo'lmaydigan kod yo'q.</td></tr>
              )}
            </tbody>
          </table>
        </Card>

        <Card className="flex min-h-0 flex-col overflow-hidden">
          <div className="flex flex-wrap items-center gap-2 border-b border-slate-200 px-3 py-2 dark:border-slate-800">
            <span className="text-sm text-slate-600 dark:text-slate-300">
              {group ? <><b>{group.name}</b> · {group.codes.length} ta kod{picked.size > 0 && `, tanlangan ${picked.size}`}</> : 'Yuqoridan mahsulotni tanlang'}
            </span>
            <Button icon={ClipboardCopy} className="ml-auto" disabled={chosen.length === 0} onClick={() => onCopy(chosen.map((c) => c.code).join('\r\n'))}>
              Kodlarni nusxalash{chosen.length > 0 && ` (${chosen.length})`}
            </Button>
            <Button icon={Trash2} disabled={chosen.length === 0} onClick={() => setConfirm(chosen)}>O'chirish</Button>
          </div>
          <div className="min-h-0 flex-1 overflow-auto">
            <table className="w-full border-collapse text-sm">
              <thead className="sticky top-0 bg-slate-50 text-left text-xs font-semibold text-slate-500 dark:bg-slate-900 dark:text-slate-400">
                <tr>
                  <th className="w-8 border-b border-slate-200 px-3 py-2 dark:border-slate-800">
                    <input type="checkbox" aria-label="Hammasini tanlash" className="accent-brand-600" disabled={!group}
                      checked={!!group && picked.size === group.codes.length && picked.size > 0}
                      onChange={(e) => setPicked(e.target.checked && group ? new Set(group.codes.map(codeKey)) : new Set())} />
                  </th>
                  {['Markirovka kodi', 'Sabab', 'my.soliq.uz dagi nomi', 'Baza', 'Vaqt'].map((h) => <th key={h} className="border-b border-slate-200 px-3 py-2 dark:border-slate-800">{h}</th>)}
                </tr>
              </thead>
              <tbody>
                {group?.codes.map((c) => {
                  const k = codeKey(c);
                  return (
                    <tr key={k} className="border-b border-slate-100 dark:border-slate-800/70">
                      <td className="px-3 py-1.5">
                        <input type="checkbox" className="accent-brand-600" checked={picked.has(k)}
                          onChange={(e) => setPicked((p) => { const n = new Set(p); if (e.target.checked) n.add(k); else n.delete(k); return n; })} />
                      </td>
                      <td className="select-text break-all px-3 py-1.5 font-mono text-xs">{c.code}</td>
                      <td className="px-3 py-1.5 text-slate-600 dark:text-slate-300">{c.reason}</td>
                      <td className="px-3 py-1.5 text-slate-600 dark:text-slate-300">{c.product}</td>
                      <td className="px-3 py-1.5 text-slate-500">{c.db}</td>
                      <td className="whitespace-nowrap px-3 py-1.5 text-slate-500">{fmtTime(c.time)}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </Card>
      </div>

      {confirm && (
        <ConfirmDialog title={`${confirm.length} ta kod ro'yxatdan o'chirilsinmi?`} confirmText="Ha, o'chirish"
          onCancel={() => setConfirm(null)} onConfirm={() => { const l = confirm; setConfirm(null); void remove(l); }}>
          <p>Kodlar faqat shu umumiy ro'yxatdan o'chadi. Markirovka panelining o'z xato bazasiga ta'sir qilmaydi.</p>
        </ConfirmDialog>
      )}
    </div>
  );
}
