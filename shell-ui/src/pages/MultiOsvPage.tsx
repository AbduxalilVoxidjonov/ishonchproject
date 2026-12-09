import { useEffect, useMemo, useState, useSyncExternalStore } from 'react';
import { AlertTriangle, CheckCircle2, FolderOpen, Loader2, Play, Square, XCircle } from 'lucide-react';
import { bridge } from '../lib/bridge';
import { formatCell, monthRange } from '../lib/format';
import { Button, Card, PageHeader, cx } from '../components/ui';
import type { SavedFile } from '../lib/types';

type ReadyBase = { id: number; firm: string; db: string; ready: boolean };
type Row = { id: number; firm: string; db: string; status: 'running' | 'ok' | 'failed'; rows: number; closeDr: number | null; closeCr: number | null; error: string | null; seconds: number };
type Result = { rows: Row[]; file: SavedFile | null };

const money = { key: 'm', title: '', kind: 'money' as const };
const pad = (n: number) => String(n).padStart(2, '0');
/** Chorak (1–4) yoki butun yil (0) oralig'i: yyyy-MM-dd. */
function quarterRange(year: number, q: number) {
  if (q === 0) return { from: `${year}-01-01`, to: `${year}-12-31` };
  const m1 = (q - 1) * 3 + 1, m2 = m1 + 2;
  return { from: `${year}-${pad(m1)}-01`, to: `${year}-${pad(m2)}-${pad(new Date(year, m2, 0).getDate())}` };
}

/*
 * Ish holati sahifadan tashqarida saqlanadi: boshqa bo'limga o'tib qaytganda natija va davom etayotgan jarayon yo'qolmaydi
 * (C# tomonida bir vaqtda bitta ish ketadi, shuning uchun jarayon hodisalari oxirgi ishga tegishli).
 */
type RunState = { progress: Map<number, Row>; running: boolean; result: Result | null; error: string | null; year: number; range: { from: string; to: string }; account: string };
const runs = new Map<OsvKind, RunState>();
const listeners = new Set<() => void>();
let version = 0;
let activeKind: OsvKind | null = null;
let wired = false;
const emit = () => { version++; listeners.forEach((l) => l()); };
const runOf = (k: OsvKind): RunState => {
  let r = runs.get(k);
  if (!r) runs.set(k, r = { progress: new Map(), running: false, result: null, error: null, year: new Date().getFullYear(), range: monthRange(-1), account: defaultAccount(k) });
  return r;
};
const patch = (k: OsvKind, p: Partial<RunState>) => { Object.assign(runOf(k), p); emit(); };
function wire() {
  if (wired) return;
  wired = true;
  bridge.on('multiOsv.progress', (d) => {
    if (!activeKind) return;
    const r = d as Row;
    const st = runOf(activeKind);
    st.progress = new Map(st.progress).set(r.id, r);
    emit();
  });
}
const selKey = 'ishonch.multiOsv.ids';
const defaultAccount = (k: OsvKind) => (k === 'material' ? '2910' : '2900');

/**
 * «Ko'p baza ОСВ»: bir nechta bazani belgilab, bitta hisob bo'yicha «ОСВ по счету» ni bitta Excel ga yig'ish
 * (Jamlanma + har firma varag'i). Bir vaqtda 2 ta baza; faqat o'qiydi.
 */
export type OsvKind = 'osv' | 'vedomost' | 'material' | 'dtkt';
const copy: Record<OsvKind, { title: string; sub: string }> = {
  osv: { title: "Ko'p baza ОСВ", sub: "Bitta hisob bo'yicha «ОСВ по счету» — tanlangan bazalardan bitta Excel ga (Jamlanma + har firma varag'i). Faqat o'qiydi." },
  vedomost: { title: 'Vedomost', sub: "Оборотно-сальдовая ведомость (barcha hisoblar) — tanlangan bazalardan COM orqali; Excel (Jamlanma + har firma varag'i) va JSON. Faqat o'qiydi." },
  dtkt: { title: 'Dt--Kt', sub: "4010, 4310, 6010, 6310 hisoblari kontragentlar va INN bo'yicha (БУ) — tanlangan bazalardan COM orqali; Excel (Jamlanma + har firma varag'i) va JSON. Faqat o'qiydi." },
  material: { title: 'Tovar astatka', sub: "Tovar astatka: tanlangan davrning har oyi uchun tovarlar IKPU bilan — miqdor va summa (qoldiq, kirim, chiqim). Excel: har oy alohida list; JSON ham. COM orqali, faqat o'qiydi." },
};

export function MultiOsvPage({ kind = 'osv', onNotify }: { kind?: OsvKind; onNotify: (text: string, tone: 'success' | 'error') => void }) {
  const [bases, setBases] = useState<ReadyBase[] | null>(null);
  const [checked, setChecked] = useState<Set<number>>(() => {
    try { return new Set(JSON.parse(localStorage.getItem(selKey) ?? '[]') as number[]); } catch { return new Set(); }
  });
  const [filter, setFilter] = useState('');
  wire();
  useSyncExternalStore((l) => { listeners.add(l); return () => listeners.delete(l); }, () => version);
  const st = runOf(kind);
  const { year, range, account, progress, running, result, error } = st;
  const setYear = (y: number) => patch(kind, { year: y });
  const setAccount = (a: string) => patch(kind, { account: a });
  const setRange = (r: ((p: { from: string; to: string }) => { from: string; to: string }) | { from: string; to: string }) =>
    patch(kind, { range: typeof r === 'function' ? r(runOf(kind).range) : r });
  const setError = (e: string | null) => patch(kind, { error: e });

  useEffect(() => {
    bridge.call<ReadyBase[]>('multiOsv.bases').then(setBases).catch((e) => setError(e instanceof Error ? e.message : String(e)));
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  const toggle = (ids: number[], on: boolean) => setChecked((s) => {
    const n = new Set(s);
    ids.forEach((id) => (on ? n.add(id) : n.delete(id)));
    try { localStorage.setItem(selKey, JSON.stringify([...n])); } catch { /* saqlanmasa ham ishlaydi */ }
    return n;
  });

  const shown = useMemo(() => {
    const q = filter.trim().toLowerCase();
    return (bases ?? []).filter((b) => b.ready && (!q || `${b.firm} ${b.db}`.toLowerCase().includes(q)));
  }, [bases, filter]);
  const selected = (bases ?? []).filter((b) => b.ready && checked.has(b.id));
  const readyCount = (bases ?? []).filter((b) => b.ready).length;
  const needAccount = kind !== 'vedomost' && kind !== 'dtkt';
  const validAccount = !needAccount || /^\d{2,6}$/.test(account.trim());

  const run = async () => {
    activeKind = kind;
    patch(kind, { running: true, error: null, result: null, progress: new Map() });
    try {
      const r = await bridge.call<Result>('multiOsv.run', { ids: selected.map((b) => b.id), account: account.trim(), kind, from: range.from, to: range.to });
      patch(kind, { result: r });
      if (r.file) onNotify(`Saqlandi: ${r.file.name}`, 'success');
    } catch (e) {
      patch(kind, { error: e instanceof Error ? e.message : String(e) });
    } finally {
      patch(kind, { running: false });
    }
  };

  const rows: Row[] = result?.rows ?? [...progress.values()];

  return (
    <div className="flex h-full flex-col">
      <PageHeader title={copy[kind].title} subtitle={copy[kind].sub} />

      <Card className="mb-4 p-4">
        <div className="flex flex-wrap items-end gap-4">
          {needAccount && <label className="text-sm">
            <div className="mb-1.5 text-xs font-medium text-slate-500">Hisob</div>
            <input value={account} onChange={(e) => setAccount(e.target.value)} maxLength={6} placeholder="2900" className={cx(inputCls, 'w-24')} />
          </label>}
          <label className="text-sm">
            <div className="mb-1.5 text-xs font-medium text-slate-500">Dan</div>
            <input type="date" value={range.from} onChange={(e) => setRange((r) => ({ ...r, from: e.target.value }))} className={inputCls} />
          </label>
          <label className="text-sm">
            <div className="mb-1.5 text-xs font-medium text-slate-500">Gacha</div>
            <input type="date" value={range.to} onChange={(e) => setRange((r) => ({ ...r, to: e.target.value }))} className={inputCls} />
          </label>
          <label className="text-sm">
            <div className="mb-1.5 text-xs font-medium text-slate-500">Yil</div>
            <select value={year} onChange={(e) => setYear(Number(e.target.value))} className={inputCls}>
              {Array.from({ length: 6 }, (_, i) => new Date().getFullYear() - i).map((y) => <option key={y} value={y}>{y}</option>)}
            </select>
          </label>
          <div className="flex gap-1">
            {[1, 2, 3, 4].map((q) => {
              const r = quarterRange(year, q);
              return <Button key={q} variant={range.from === r.from && range.to === r.to ? 'primary' : 'ghost'} onClick={() => setRange(r)}>{q}-chorak</Button>;
            })}
            <Button variant={range.from === `${year}-01-01` && range.to === `${year}-12-31` ? 'primary' : 'ghost'} onClick={() => setRange(quarterRange(year, 0))}>Butun yil</Button>
          </div>
          <div className="flex gap-1">
            <Button variant="ghost" onClick={() => setRange(monthRange(0))}>Joriy oy</Button>
            <Button variant="ghost" onClick={() => setRange(monthRange(-1))}>O'tgan oy</Button>
          </div>
          <div className="ml-auto flex gap-2">
            {running && <Button icon={Square} onClick={() => void bridge.call('multiOsv.cancel')}>To'xtatish</Button>}
            <Button variant="primary" icon={running ? Loader2 : Play} className={cx(running && '[&>svg]:animate-spin')}
              disabled={running || selected.length === 0 || !validAccount || !range.from || !range.to} onClick={() => void run()}>
              {running ? `Yig'ilmoqda… ${[...progress.values()].filter((r) => r.status !== 'running').length}/${selected.length}` : `Yig'ish (${selected.length} baza)`}
            </Button>
          </div>
        </div>
        {needAccount && account.trim() && !validAccount && <p className="mt-2 text-xs text-amber-700">Hisob kodi 2–6 raqam (masalan 2900 — 29xx guruhi, 2910 — faqat shu hisob).</p>}
      </Card>

      {error && (
        <div className="mb-4 flex items-start gap-3 rounded-xl border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800 dark:border-red-500/30 dark:bg-red-950/50 dark:text-red-200">
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" /> <span>{error}</span>
        </div>
      )}

      <div className="grid min-h-0 flex-1 gap-4 lg:grid-cols-[minmax(260px,1fr)_2fr]">
        <Card className="flex min-h-0 flex-col overflow-hidden">
          <div className="flex items-center gap-2 border-b border-slate-200 p-3 dark:border-slate-800">
            <input value={filter} onChange={(e) => setFilter(e.target.value)} placeholder="Qidirish: firma, baza…" className={cx(inputCls, 'min-w-0 flex-1')} />
            <Button variant="ghost" onClick={() => toggle(shown.filter((b) => b.ready).map((b) => b.id), true)}>Hammasi</Button>
            <Button variant="ghost" onClick={() => toggle(shown.map((b) => b.id), false)}>Hech biri</Button>
          </div>
          <div className="min-h-0 flex-1 overflow-auto p-1.5">
            {bases === null && <div className="p-4 text-sm text-slate-400">Yuklanmoqda…</div>}
            {bases && readyCount === 0 && (
              <p className="m-2 rounded-lg bg-amber-50 p-3 text-xs text-amber-800 dark:bg-amber-500/10 dark:text-amber-300">
                COM ga ulangan baza yo'q. Sozlamalar → 1C bazalari da bazalarni belgilab, umumiy login va parol qo'ying — ular shu yerda chiqadi.
              </p>
            )}
            {shown.map((b) => (
              <label key={b.id} title={b.ready ? '' : "1C login qo'yilmagan — Sozlamalar → 1C bazalari"} className={cx('flex items-center gap-2.5 rounded-lg px-2.5 py-1.5 text-sm', b.ready ? 'cursor-pointer hover:bg-slate-50 dark:hover:bg-slate-800/50' : 'cursor-not-allowed opacity-45')}>
                <input type="checkbox" disabled={!b.ready} checked={b.ready && checked.has(b.id)} onChange={(e) => toggle([b.id], e.target.checked)} className="h-4 w-4 accent-brand-600" />
                <span className="min-w-0 flex-1 truncate text-slate-800 dark:text-slate-100">{b.firm}</span>
                <span className="shrink-0 text-xs text-slate-400">{b.db}</span>
              </label>
            ))}
          </div>
        </Card>

        <Card className="flex min-h-0 flex-col overflow-hidden">
          <div className="flex items-center gap-3 border-b border-slate-200 px-4 py-3 dark:border-slate-800">
            <h2 className="font-semibold text-slate-900 dark:text-white">Natija</h2>
            {result?.file && (
              <Button icon={FolderOpen} className="ml-auto" title={result.file.path}
                onClick={() => void bridge.call('clipboard.copy', { text: result.file!.path }).then(() => onNotify("Fayl yo'li nusxalandi", 'success'))}>
                {result.file.name}
              </Button>
            )}
          </div>
          <div className="min-h-0 flex-1 overflow-auto">
            <table className="w-full border-collapse text-sm">
              <thead className="sticky top-0 bg-slate-50 text-xs font-semibold text-slate-500 dark:bg-slate-900 dark:text-slate-400">
                <tr>
                  {['Firma', 'Holat', 'Qatorlar', 'Oxiri Dt', 'Oxiri Kt', 'Vaqt'].map((h, i) => (
                    <th key={h} className={cx('border-b border-slate-200 px-3 py-2.5 dark:border-slate-800', i >= 2 ? 'text-right' : 'text-left')}>{h}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.id} className={cx('border-b border-slate-100 dark:border-slate-800/70', r.status === 'failed' && 'bg-amber-50 dark:bg-amber-500/10')}>
                    <td className="px-3 py-2 text-slate-800 dark:text-slate-100">{r.firm} <span className="text-xs text-slate-400">{r.db}</span></td>
                    <td className="px-3 py-2">
                      {r.status === 'running' && <span className="inline-flex items-center gap-1.5 text-slate-500"><Loader2 className="h-3.5 w-3.5 animate-spin" /> olinmoqda</span>}
                      {r.status === 'ok' && <span className="inline-flex items-center gap-1.5 text-emerald-600"><CheckCircle2 className="h-3.5 w-3.5" /> tayyor</span>}
                      {r.status === 'failed' && <span className="inline-flex items-start gap-1.5 text-red-600" title={r.error ?? ''}><XCircle className="mt-0.5 h-3.5 w-3.5 shrink-0" /> {r.error}</span>}
                    </td>
                    <td className="px-3 py-2 text-right tabular-nums">{r.status === 'ok' ? r.rows : ''}</td>
                    <td className="px-3 py-2 text-right tabular-nums">{r.closeDr != null ? formatCell(money, r.closeDr) : ''}</td>
                    <td className="px-3 py-2 text-right tabular-nums">{r.closeCr != null ? formatCell(money, r.closeCr) : ''}</td>
                    <td className="px-3 py-2 text-right text-xs text-slate-400">{r.seconds ? `${r.seconds.toFixed(0)} s` : ''}</td>
                  </tr>
                ))}
                {rows.length === 0 && (
                  <tr><td colSpan={6} className="p-8 text-center text-slate-400">Bazalarni belgilab, hisob va davrni tanlang, so'ng «Yig'ish» ni bosing.</td></tr>
                )}
              </tbody>
            </table>
          </div>
        </Card>
      </div>
    </div>
  );
}

const inputCls =
  'h-9 rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:[color-scheme:dark] dark:focus:ring-brand-500/20';
