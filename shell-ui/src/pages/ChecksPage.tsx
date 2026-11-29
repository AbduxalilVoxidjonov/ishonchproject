import { useEffect, useMemo, useState } from 'react';
import { AlertTriangle, FileSpreadsheet, Loader2, Play, Search, Square } from 'lucide-react';
import { bridge } from '../lib/bridge';
import { formatMoney, isoDate } from '../lib/format';
import type { BatchCheckRow, BatchInfo, SavedFile } from '../lib/types';
import { Button, Card, PageHeader, cx } from '../components/ui';

const statusMeta: Record<BatchCheckRow['status'], { text: string; cls: string; rank: number }> = {
  failed: { text: 'Ulanmadi', cls: 'bg-slate-200 text-slate-700 dark:bg-slate-700 dark:text-slate-200', rank: 0 },
  error: { text: 'Xato bor', cls: 'bg-red-100 text-red-700 dark:bg-red-500/15 dark:text-red-300', rank: 1 },
  warn: { text: 'Ogohlantirish', cls: 'bg-amber-100 text-amber-800 dark:bg-amber-500/15 dark:text-amber-300', rank: 2 },
  ok: { text: 'Joyida', cls: 'bg-emerald-100 text-emerald-700 dark:bg-emerald-500/15 dark:text-emerald-300', rank: 3 },
};

/** «Hamma firmalar» — 1C login saqlangan barcha bazalar bo'yicha tekshiruv (navbat bilan, 2 tadan). */
export function ChecksPage({ onNotify }: { onNotify: (text: string, tone: 'success' | 'error') => void }) {
  const [info, setInfo] = useState<BatchInfo | null>(null);
  const [rows, setRows] = useState<BatchCheckRow[]>([]);
  const [date, setDate] = useState(() => isoDate(new Date()));
  const [running, setRunning] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [query, setQuery] = useState('');

  useEffect(() => {
    bridge.call<BatchInfo>('checks.batchInfo').then((i) => { setInfo(i); setRows(i.lastRows); setRunning(i.running); if (i.lastDate) setDate(i.lastDate); })
      .catch((e) => setError(e instanceof Error ? e.message : String(e)));
    return bridge.on('checks.progress', (d) => {
      const row = d as BatchCheckRow;
      setRows((rs) => [...rs.filter((r) => r.id !== row.id), row]);
    });
  }, []);

  const run = async () => {
    setRunning(true);
    setError(null);
    setRows([]);
    try {
      const result = await bridge.call<BatchCheckRow[]>('checks.batch', { date });
      setRows(result);
      const bad = result.filter((r) => r.status === 'error').length;
      onNotify(`Tekshiruv tugadi: ${result.length} baza, ${bad} tasida xato`, 'success');
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setRunning(false);
      bridge.call<BatchInfo>('checks.batchInfo').then(setInfo).catch(() => undefined);
    }
  };

  const exportExcel = async () => {
    try {
      const f = await bridge.call<SavedFile>('checks.export');
      onNotify(`Saqlandi: ${f.name}`, 'success');
    } catch (e) { onNotify(e instanceof Error ? e.message : String(e), 'error'); }
  };

  const sorted = useMemo(() => {
    const q = query.trim().toLowerCase();
    return rows.filter((r) => !q || r.firm.toLowerCase().includes(q))
      .sort((a, b) => statusMeta[a.status].rank - statusMeta[b.status].rank || b.errors - a.errors || a.firm.localeCompare(b.firm));
  }, [rows, query]);

  const counts = (['failed', 'error', 'warn', 'ok'] as const).map((s) => [s, rows.filter((r) => r.status === s).length] as const);
  const total = info?.ready ?? 0;

  return (
    <div className="mx-auto flex h-full max-w-6xl flex-col">
      <PageHeader title="Hamma firmalar tekshiruvi"
        subtitle={info ? `${info.total} ta bazadan ${info.ready} tasida 1C login saqlangan — shular tekshiriladi` : 'Yuklanmoqda…'}>
        <Button icon={FileSpreadsheet} onClick={() => void exportExcel()} disabled={running || rows.length === 0}>Excel</Button>
      </PageHeader>

      <Card className="mb-4 p-4">
        <div className="flex flex-wrap items-end gap-4">
          <label className="text-sm">
            <div className="mb-1.5 text-xs font-medium text-slate-500">Sana holatiga</div>
            <input type="date" value={date} onChange={(e) => setDate(e.target.value)} disabled={running}
              className="h-9 rounded-lg border border-slate-200 bg-white px-2.5 text-sm dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:[color-scheme:dark]" />
          </label>
          <p className="max-w-xl text-xs text-slate-500">
            Har bazada: ОСВ balansi, kassa/bankda manfiy qoldiq va manfiy kunlar, ombordagi kredit qoldiq, qarzlar jamlanishi, soliqlar.
            Bir vaqtda 2 ta baza, har biriga 5 daqiqagacha. 1C ga hech narsa yozilmaydi.
          </p>
          {running ? (
            <Button icon={Square} className="ml-auto" onClick={() => void bridge.call('checks.cancel')}>To'xtatish</Button>
          ) : (
            <Button variant="primary" icon={Play} className="ml-auto" onClick={() => void run()} disabled={!date || total === 0}>Tekshirishni boshlash</Button>
          )}
        </div>
        {running && (
          <div className="mt-3">
            <div className="mb-1 flex items-center gap-2 text-xs text-slate-500"><Loader2 className="h-3.5 w-3.5 animate-spin" /> {rows.length} / {total} baza tekshirildi</div>
            <div className="h-1.5 overflow-hidden rounded-full bg-slate-100 dark:bg-slate-800">
              <div className="h-full bg-brand-600 transition-all" style={{ width: `${total ? Math.min(100, (rows.length / total) * 100) : 0}%` }} />
            </div>
          </div>
        )}
        {info && info.ready === 0 && (
          <p className="mt-3 text-sm text-amber-700 dark:text-amber-400">Hech bir baza uchun 1C login saqlanmagan: Hisobotlar → «1C ulanish» da «Eslab qolish» bilan saqlang.</p>
        )}
      </Card>

      {error && (
        <div className="mb-4 flex items-start gap-3 rounded-xl border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800 dark:border-red-500/30 dark:bg-red-950/50 dark:text-red-200">
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" /> <span>{error}</span>
        </div>
      )}

      {rows.length > 0 && (
        <Card className="flex min-h-0 flex-1 flex-col overflow-hidden">
          <div className="flex flex-wrap items-center gap-2 border-b border-slate-200 px-4 py-3 dark:border-slate-800">
            {counts.filter(([, n]) => n > 0).map(([s, n]) => (
              <span key={s} className={cx('rounded-full px-2.5 py-1 text-xs font-medium', statusMeta[s].cls)}>{statusMeta[s].text}: {n}</span>
            ))}
            <label className="relative ml-auto">
              <Search className="pointer-events-none absolute left-2.5 top-2.5 h-4 w-4 text-slate-400" />
              <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Firma bo'yicha qidirish"
                className="h-9 w-64 rounded-lg border border-slate-200 bg-white pl-8 pr-2.5 text-sm dark:border-slate-700 dark:bg-slate-900 dark:text-white" />
            </label>
          </div>
          <div className="min-h-0 flex-1 overflow-auto">
            <table className="w-full border-collapse text-sm">
              <thead className="sticky top-0 z-10 bg-slate-50 text-xs font-semibold text-slate-500 dark:bg-slate-900 dark:text-slate-400">
                <tr>
                  <th className="px-3 py-2.5 text-left">Firma</th>
                  <th className="px-3 py-2.5 text-left">Holat</th>
                  <th className="px-3 py-2.5 text-right">Xato</th>
                  <th className="px-3 py-2.5 text-right">Ogoh.</th>
                  <th className="px-3 py-2.5 text-left">Asosiy muammo</th>
                  <th className="px-3 py-2.5 text-right">Kassa + bank</th>
                </tr>
              </thead>
              <tbody>
                {sorted.map((r) => (
                  <tr key={r.id} className="border-b border-slate-100 hover:bg-slate-50 dark:border-slate-800/70 dark:hover:bg-slate-800/40">
                    <td className="px-3 py-2 font-medium text-slate-800 dark:text-slate-100">{r.firm}</td>
                    <td className="px-3 py-2"><span className={cx('rounded-full px-2 py-0.5 text-xs font-medium', statusMeta[r.status].cls)}>{statusMeta[r.status].text}</span></td>
                    <td className="px-3 py-2 text-right tabular-nums">{r.errors || ''}</td>
                    <td className="px-3 py-2 text-right tabular-nums">{r.warnings || ''}</td>
                    <td className="px-3 py-2 text-slate-600 dark:text-slate-300">{r.error ?? r.topIssue}</td>
                    <td className={cx('whitespace-nowrap px-3 py-2 text-right tabular-nums', (r.money ?? 0) < 0 ? 'text-red-600' : 'text-slate-700 dark:text-slate-200')}>
                      {r.money === null ? '' : formatMoney(r.money)}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="border-t border-slate-200 px-4 py-2 text-xs text-slate-400 dark:border-slate-800">
            Batafsil — Excel faylida (har firma alohida varaqda) yoki Hisobotlar → «Tekshiruv» da tanlangan baza uchun.
          </p>
        </Card>
      )}
    </div>
  );
}
