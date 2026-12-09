import { useEffect, useState } from 'react';
import { AlertTriangle, CheckCircle2, FileCog, Loader2, Play, Search, Square } from 'lucide-react';
import { bridge } from '../lib/bridge';
import { monthRange, toTsv } from '../lib/format';
import type { BaseInfo, ReportTable, SavedFile } from '../lib/types';
import { Button, Card, PageHeader, cx } from '../components/ui';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { ReportView } from './ReportsPage';

export type DocJobKind = 'bankPost' | 'purchaseFill';

/** Kirim to'ldirish sozlamalari — har baza uchun shu kompyuterda eslab qolinadi (bo'lmasa ham ishlaydi). */
type PurchaseOpts = { marked: string; unmarked: string; furniture: string; division: string; words: string; months: number };
const defaultOpts: PurchaseOpts = {
  marked: '', unmarked: '', furniture: '', division: 'Основное подразделение',
  words: 'мебел, mebel, стол, стул, шкаф, диван, кресл, кроват, комод, тумб, полк, стеллаж', months: 3,
};
const optsKey = (id: number) => `ishonch.purchase.${id}`;
function loadOpts(id: number): PurchaseOpts {
  try {
    const s = localStorage.getItem(optsKey(id));
    return s ? { ...defaultOpts, ...(JSON.parse(s) as Partial<PurchaseOpts>) } : defaultOpts;
  } catch { return defaultOpts; }
}
function saveOpts(id: number, o: PurchaseOpts) { try { localStorage.setItem(optsKey(id), JSON.stringify(o)); } catch { /* saqlanmasa ham ishlaydi */ } }

const texts: Record<DocJobKind, { title: string; hint: string; method: string; doc: string }> = {
  bankPost: {
    title: "Bank o'tkazish",
    hint: "O'tkazilmagan bank hujjatlarini to'ldirib, o'tkazish",
    method: 'bankPost.run',
    doc: '«Поступление на расчетный счет» va «Списание с расчетного счета»',
  },
  purchaseFill: {
    title: "Kirim to'ldirish",
    hint: "Didox/ЭДО dan tushgan o'tkazilmagan kirimlarni to'ldirib, o'tkazish",
    method: 'purchase.run',
    doc: '«Поступление товаров и услуг»',
  },
};

/** Natija har baza va tur uchun saqlanadi (dastur ochiq turganda). */
const saved = new Map<string, { table: ReportTable; range: { from: string; to: string }; written: boolean }>();

/**
 * Ikki bosqich: «Tekshirish» — 1C ga hech narsa yozilmaydi, har hujjat uchun nima qilinishi ko'rsatiladi; «Bajarish» —
 * tasdiqdan keyin faqat «Tayyor» hujjatlar to'ldirilib o'tkaziladi.
 */
export function DocJobPage({ kind, selected, onOpenConnection, onCopy, onNotify }: {
  kind: DocJobKind;
  selected: BaseInfo | null;
  onOpenConnection: () => void;
  onCopy: (text: string) => void;
  onNotify: (text: string, tone: 'success' | 'error') => void;
}) {
  const t = texts[kind];
  const key = selected ? `${selected.id}:${kind}` : '';
  const [range, setRange] = useState(() => monthRange(-1));
  const [table, setTable] = useState<ReportTable | null>(null);
  const [written, setWritten] = useState(false);
  const [running, setRunning] = useState<'check' | 'write' | null>(null);
  const [progress, setProgress] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [confirm, setConfirm] = useState<string[] | null>(null);
  const [opts, setOpts] = useState<PurchaseOpts>(defaultOpts);
  const [warehouses, setWarehouses] = useState<string[]>([]);

  useEffect(() => {
    const s = saved.get(key);
    setTable(s?.table ?? null);
    setWritten(s?.written ?? false);
    if (s) setRange(s.range);
    setError(null);
    if (selected) setOpts(loadOpts(selected.id));
    setWarehouses([]);
  }, [key]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => bridge.on('automation.progress', (d) => setProgress((d as { count: number }).count)), []);

  if (!selected) return null;

  const updateOpts = (patch: Partial<PurchaseOpts>) => setOpts((o) => { const n = { ...o, ...patch }; saveOpts(selected.id, n); return n; });

  const loadWarehouses = async () => {
    try { setWarehouses(await bridge.call<string[]>('purchase.warehouses', { id: selected.id })); }
    catch (e) { setError(e instanceof Error ? e.message : String(e)); }
  };

  const call = async (ids: string[] | null) => {
    setRunning(ids ? 'write' : 'check');
    setProgress(0);
    setError(null);
    try {
      const args: Record<string, unknown> = { id: selected.id, from: range.from, to: range.to, ...(ids ? { ids } : {}) };
      if (kind === 'purchaseFill') Object.assign(args, opts);
      const r = await bridge.call<ReportTable>(t.method, args);
      setTable(r);
      setWritten(!!ids);
      saved.set(key, { table: r, range, written: !!ids });
      if (ids) onNotify("1C ga yozish tugadi — natijani tekshiring", 'success');
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setRunning(null);
    }
  };

  const readyIds = table && !written ? table.rows.filter((r) => r._ready === true && typeof r._id === 'string').map((r) => r._id as string) : [];
  const purchaseOk = kind !== 'purchaseFill' || (opts.marked.trim() && opts.unmarked.trim() && opts.division.trim());

  return (
    <div className="flex h-full flex-col overflow-y-auto">
      <PageHeader title={t.title} subtitle={`${selected.firm} · ${selected.db} — ${t.hint}`}>
        <div className="flex gap-2">
          {kind === 'bankPost' && (
            <Button icon={FileCog} onClick={() => void bridge.call('bankPost.rules').catch((e) => onNotify(String(e), 'error'))}
              title="Kalit so'z → maydonlar qoidalari (bank komissiyasi, soliqlar, karta tushumlari). Saqlangach keyingi tekshiruvda ishlaydi.">
              Qoidalar fayli
            </Button>
          )}
          <Button onClick={onOpenConnection} title="Sozlamalar → 1C bazalari">1C ulanish</Button>
        </div>
      </PageHeader>

      <Card className="mb-4 p-4">
        <div className="flex flex-wrap items-end gap-4">
          <label className="text-sm">
            <div className="mb-1.5 text-xs font-medium text-slate-500">Dan</div>
            <input type="date" value={range.from} onChange={(e) => setRange((r) => ({ ...r, from: e.target.value }))} className={inputCls} />
          </label>
          <label className="text-sm">
            <div className="mb-1.5 text-xs font-medium text-slate-500">Gacha</div>
            <input type="date" value={range.to} onChange={(e) => setRange((r) => ({ ...r, to: e.target.value }))} className={inputCls} />
          </label>
          <div className="flex gap-1">
            <Button variant="ghost" onClick={() => setRange(monthRange(0))}>Joriy oy</Button>
            <Button variant="ghost" onClick={() => setRange(monthRange(-1))}>O'tgan oy</Button>
          </div>
          <div className="ml-auto flex gap-2">
            {running && (
              <Button icon={Square} onClick={() => void bridge.call('automation.cancel')} title="1C dagi vazifani to'xtatish (bajarilganlari qoladi)">To'xtatish</Button>
            )}
            <Button variant="primary" icon={running === 'check' ? Loader2 : Search} disabled={!!running || !range.from || !range.to || !purchaseOk}
              className={cx(running === 'check' && '[&>svg]:animate-spin')} onClick={() => void call(null)}>
              {running === 'check' ? `Tekshirilmoqda… ${progress || ''}` : 'Tekshirish'}
            </Button>
          </div>
        </div>

        {kind === 'purchaseFill' && (
          <div className="mt-4 grid gap-3 border-t border-slate-100 pt-4 sm:grid-cols-2 lg:grid-cols-4 dark:border-slate-800">
            <datalist id="purchase-warehouses">{warehouses.map((w) => <option key={w} value={w} />)}</datalist>
            {([['marked', 'Markirovkali tovar skladi'], ['unmarked', 'Markirovkasiz tovar skladi'], ['furniture', 'Mebel skladi (ixtiyoriy)']] as const).map(([k, label]) => (
              <label key={k} className="text-sm">
                <div className="mb-1.5 text-xs font-medium text-slate-500">{label}</div>
                <input list="purchase-warehouses" value={opts[k]} onChange={(e) => updateOpts({ [k]: e.target.value })} maxLength={150}
                  onFocus={() => { if (warehouses.length === 0) void loadWarehouses(); }} className={cx(inputCls, 'w-full')} placeholder="1C dagi nomi" />
              </label>
            ))}
            <label className="text-sm">
              <div className="mb-1.5 text-xs font-medium text-slate-500">Bo'linma (Подразделение)</div>
              <input value={opts.division} onChange={(e) => updateOpts({ division: e.target.value })} maxLength={150} className={cx(inputCls, 'w-full')} />
            </label>
            <label className="text-sm sm:col-span-2 lg:col-span-3">
              <div className="mb-1.5 text-xs font-medium text-slate-500">Mebel so'zlari (tovar nomi yoki guruhida — vergul bilan)</div>
              <input value={opts.words} onChange={(e) => updateOpts({ words: e.target.value })} maxLength={2000} className={cx(inputCls, 'w-full')} />
            </label>
            <label className="text-sm">
              <div className="mb-1.5 text-xs font-medium text-slate-500">Xizmat namunasi: oxirgi necha oy</div>
              <input type="number" min={1} max={24} value={opts.months} onChange={(e) => updateOpts({ months: Math.min(24, Math.max(1, Number(e.target.value) || 3)) })} className={cx(inputCls, 'w-24')} />
            </label>
          </div>
        )}
      </Card>

      {error && (
        <div className="mb-4 flex items-start gap-3 rounded-xl border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800 dark:border-red-500/30 dark:bg-red-950/50 dark:text-red-200">
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" /> <span>{error}</span>
        </div>
      )}

      {readyIds.length > 0 && (
        <div className="mb-3 flex flex-wrap items-center gap-3 rounded-xl border border-brand-200 bg-brand-50 px-4 py-3 text-sm text-brand-900 dark:border-brand-500/30 dark:bg-brand-500/10 dark:text-brand-200">
          <CheckCircle2 className="h-4 w-4 shrink-0" />
          <span><b>{readyIds.length}</b> ta hujjat tayyor: «Bajarish» ularni to'ldirib <b>o'tkazadi</b> (Провести). «Qo'lda» va «Xato» qatorlariga tegilmaydi.</span>
          <Button variant="primary" icon={running === 'write' ? Loader2 : Play} disabled={!!running} className={cx('ml-auto', running === 'write' && '[&>svg]:animate-spin')}
            onClick={() => setConfirm(readyIds)}>
            {running === 'write' ? `Bajarilmoqda… ${progress || ''}` : `Bajarish (${readyIds.length} ta)`}
          </Button>
        </div>
      )}

      {confirm && (
        <ConfirmDialog
          title={`1C da ${confirm.length} ta hujjat o'tkaziladi`}
          confirmText="Ha, bajarish"
          onCancel={() => setConfirm(null)}
          onConfirm={() => { const ids = confirm; setConfirm(null); void call(ids); }}
        >
          <p>Baza: <b>{selected.firm} · {selected.db}</b>, davr {range.from} — {range.to}</p>
          <p>{t.doc}: tekshiruvda ko'rsatilgan maydonlar yoziladi va hujjatlar <b>o'tkaziladi</b>. Hujjat 1C da o'zgargan bo'lsa — qayta tekshiriladi.</p>
          <p>«1C ga yozishga ruxsat» sozlamasi yoqilgan bo'lishi kerak.</p>
        </ConfirmDialog>
      )}

      {table && (
        <div className="flex min-h-[360px] flex-1 flex-col">
        <ReportView
          table={table}
          onCopy={() => onCopy(toTsv(table))}
          onExcel={async () => {
            try {
              const f = await bridge.call<SavedFile>('report.excel');
              onNotify(`Saqlandi: ${f.name}`, 'success');
            } catch (e) { onNotify(e instanceof Error ? e.message : String(e), 'error'); }
          }}
        />
        </div>
      )}
      {!table && !error && !running && (
        <div className="grid flex-1 place-items-center px-6 text-center text-sm text-slate-400">
          Davrni tanlab «Tekshirish» ni bosing — 1C ga hech narsa yozilmaydi, har hujjat uchun nima qilinishi ko'rsatiladi.
        </div>
      )}
    </div>
  );
}

const inputCls =
  'h-9 rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:[color-scheme:dark] dark:focus:ring-brand-500/20';
