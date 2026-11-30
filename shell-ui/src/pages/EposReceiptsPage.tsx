import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { ClipboardCopy, Download, Loader2, Receipt, RotateCcw, Search, Undo2, X } from 'lucide-react';
import { bridge } from '../lib/bridge';
import { formatDate, formatMoney } from '../lib/format';
import type { EposItem, EposReceipt } from '../lib/types';
import { Button, Card, PageHeader, cx } from '../components/ui';
import { SheetTable, type SheetColumn } from '../components/SheetTable';

const inputCls =
  'h-9 rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:[color-scheme:dark] dark:focus:ring-brand-500/20';

const fmtTime = (t: string) => `${formatDate(t.slice(0, 10))} ${t.slice(11, 19)}`;
const showCode = (c: string) => c.replace(/[\u0000-\u001f]/g, '␝'); // GS ajratuvchi ko'rinadigan belgi bilan
const tsvNum = (n: number) => n.toFixed(2).replace('.', ',');

function Pill({ tone, children }: { tone: 'ok' | 'warn' | 'bad'; children: ReactNode }) {
  return (
    <span className={cx('inline-flex items-center rounded-full px-2.5 py-0.5 text-[13px] font-medium',
      tone === 'ok' ? 'bg-emerald-50 text-emerald-700 dark:bg-emerald-500/15 dark:text-emerald-300'
        : tone === 'warn' ? 'bg-amber-50 text-amber-800 dark:bg-amber-500/15 dark:text-amber-300'
          : 'bg-red-50 text-red-700 dark:bg-red-500/15 dark:text-red-300')}>
      {children}
    </span>
  );
}

function Kpi({ title, count, sum, tone }: { title: string; count: number; sum: number; tone?: string }) {
  return (
    <Card className="px-4 py-3">
      <div className="text-xs font-medium text-slate-500">{title}</div>
      <div className={cx('mt-1 text-lg font-semibold tabular-nums', tone ?? 'text-slate-900 dark:text-white')}>{formatMoney(sum)}</div>
      <div className="text-xs text-slate-400">{count} ta chek</div>
    </Card>
  );
}

/**
 * «E-POS cheklari»: E-POS Communicator orqali dasturda yaratilgan barcha fiskal cheklar (sotuv va qaytarish), barcha firmalar
 * bo'yicha. Qaysi tovar, qachon, qanchaga, qaysi fiskal moduldan va qaysi firmadan sotilgani; sotuv chekini qaytarish (vozvrat).
 */
export function EposReceiptsPage({ onCopy, onNotify }: { onCopy: (text: string) => void; onNotify: (text: string, tone: 'success' | 'error') => void }) {
  const [all, setAll] = useState<EposReceipt[]>([]);
  const [firm, setFirm] = useState('');
  const [query, setQuery] = useState('');
  const [kind, setKind] = useState<'all' | 'sale' | 'refund'>('all');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [selected, setSelected] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [importing, setImporting] = useState<string | null>(null);

  const load = useCallback(() => {
    bridge.call<EposReceipt[]>('epos.receipts').then(setAll).catch((e) => onNotify(e instanceof Error ? e.message : String(e), 'error'));
  }, [onNotify]);
  useEffect(() => { load(); return bridge.on('epos.changed', load); }, [load]);
  // Esc — chek oynasini yopish
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setSelected(null); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);
  useEffect(() => bridge.on('epos.progress', (d) => setImporting((d as { text: string }).text)), []);

  const importFromCommunicator = async () => {
    setImporting('Communicator ga ulanmoqda…');
    try {
      const res = await bridge.call<{ message: string }>('epos.import');
      onNotify(res.message, 'success');
      load();
    } catch (e) { onNotify(e instanceof Error ? e.message : String(e), 'error'); }
    finally { setImporting(null); }
  };

  // Faqat chek sotgan firmalar (har biri cheklari soni bilan)
  const firms = useMemo(() => {
    const m = new Map<string, number>();
    for (const r of all) if (r.firm) m.set(r.firm, (m.get(r.firm) ?? 0) + 1);
    return [...m.entries()].sort((a, b) => a[0].localeCompare(b[0], 'uz'));
  }, [all]);

  const rows = useMemo(() => {
    const f = firm.trim().toLocaleLowerCase('uz');
    const q = query.trim().toLocaleLowerCase('uz');
    return all.filter((r) => {
      if (kind !== 'all' && r.kind !== kind) return false;
      const day = r.time.slice(0, 10);
      if (from && day < from) return false;
      if (to && day > to) return false;
      if (f && r.firm.toLocaleLowerCase('uz') !== f) return false;
      if (q && ![r.receiptSeq, r.fiscalSign, r.module, r.terminalId, ...r.items.flatMap((i) => [i.name, i.classCode, i.label])]
        .some((v) => v.toLocaleLowerCase('uz').includes(q))) return false;
      return true;
    });
  }, [all, firm, query, kind, from, to]);

  const sales = rows.filter((r) => r.kind === 'sale');
  const refunds = rows.filter((r) => r.kind === 'refund');
  const saleSum = sales.reduce((s, r) => s + r.total, 0);
  const refundSum = refunds.reduce((s, r) => s + r.total, 0);
  const current = rows.find((r) => r.id === selected) ?? null;
  const byId = useMemo(() => new Map(all.map((r) => [r.id, r])), [all]);

  const columns: SheetColumn<EposReceipt>[] = [
    { key: 'time', title: 'Sana va vaqt', width: 170, cell: (r) => fmtTime(r.time) },
    { key: 'firm', title: 'Firma', width: 240, cell: (r) => <span className="font-medium">{r.firm || r.db}</span> },
    { key: 'inn', title: 'STIR', width: 110, cell: (r) => r.inn || '—' },
    { key: 'db', title: 'Baza', width: 90, cell: (r) => r.db },
    { key: 'module', title: 'Fiskal modul', width: 160, cell: (r) => r.module || r.terminalId || '—' },
    { key: 'seq', title: 'Chek №', width: 80, numeric: true, cell: (r) => r.receiptSeq },
    { key: 'fp', title: 'Fiskal belgi', width: 135, cell: (r) => <span className="tabular-nums">{r.fiscalSign}</span> },
    {
      key: 'src', title: 'Manba', width: 120,
      cell: (r) => r.source === 'communicator'
        ? <span className="text-sky-700 dark:text-sky-300" title={r.externalId || 'Communicator bazasidan'}>{r.externalId.startsWith('1C-') ? '1C (Communicator)' : 'Communicator'}</span>
        : <span className="text-slate-600 dark:text-slate-300">Ishonch</span>,
    },
    { key: 'items', title: 'Tovar', width: 90, numeric: true, cell: (r) => (r.legacy ? <span className="text-xs text-slate-400" title="Eski yozuv: tovarlar saqlanmagan">eski yozuv</span> : r.items.length) },
    {
      key: 'total', title: 'Jami, so\'m', width: 160, numeric: true,
      cell: (r) => <span className={cx('font-semibold', r.kind === 'refund' && 'text-red-600 dark:text-red-400')}>{r.kind === 'refund' ? '−' : ''}{formatMoney(r.total)}</span>,
      total: formatMoney(saleSum - refundSum),
    },
    {
      key: 'kind', title: 'Turi / holat', width: 170,
      cell: (r) => r.kind === 'refund'
        ? <Pill tone="bad">Qaytarish{r.refundOf && byId.get(r.refundOf) ? ` (№ ${byId.get(r.refundOf)!.receiptSeq})` : ''}</Pill>
        : r.refundedBy
          ? <Pill tone="warn">Qaytarilgan{byId.get(r.refundedBy) ? ` (№ ${byId.get(r.refundedBy)!.receiptSeq})` : ''}</Pill>
          : <Pill tone="ok">Sotuv</Pill>,
    },
  ];

  const itemColumns: SheetColumn<EposItem & { i: number }>[] = [
    { key: 'name', title: 'Tovar nomi', cell: (x) => x.name },
    { key: 'mxik', title: 'MXIK (IKPU)', width: 175, cell: (x) => x.classCode },
    { key: 'qty', title: 'Miqdor', width: 85, numeric: true, cell: (x) => x.qty.toLocaleString('ru-RU', { maximumFractionDigits: 3 }) },
    { key: 'sum', title: 'Summa, so\'m', width: 150, numeric: true, cell: (x) => formatMoney(x.sum), total: current ? formatMoney(current.total) : undefined },
    { key: 'vp', title: 'QQS %', width: 75, numeric: true, cell: (x) => `${x.vatPercent}%` },
    { key: 'vat', title: 'QQS, so\'m', width: 140, numeric: true, cell: (x) => formatMoney(x.vat), total: current ? formatMoney(current.items.reduce((s, x) => s + x.vat, 0)) : undefined },
    { key: 'label', title: 'Markirovka kodi', width: 340, cell: (x) => <span className="block break-all font-mono text-xs leading-snug">{showCode(x.label)}</span> },
  ];

  const copyTable = () => {
    const head = ['Sana', 'Firma', 'STIR', 'Baza', 'Fiskal modul', 'Chek №', 'Fiskal belgi', 'Turi', 'Tovar', 'MXIK', 'Miqdor', 'Summa', 'QQS %', 'QQS', 'Markirovka'];
    const lines = [head.join('\t')];
    for (const r of rows) {
      const base = [fmtTime(r.time), r.firm, r.inn, r.db, r.module || r.terminalId, r.receiptSeq, r.fiscalSign, r.kind === 'refund' ? 'Qaytarish' : 'Sotuv'];
      const sign = r.kind === 'refund' ? -1 : 1;
      if (r.items.length === 0) lines.push([...base, '', '', '', tsvNum(sign * r.total), '', '', ''].join('\t'));
      for (const i of r.items) lines.push([...base, i.name, i.classCode, String(i.qty).replace('.', ','), tsvNum(sign * i.sum), String(i.vatPercent), tsvNum(sign * i.vat), i.label].join('\t'));
    }
    onCopy(lines.join('\r\n'));
  };

  const refund = async (r: EposReceipt) => {
    setBusy(true);
    try {
      const res = await bridge.call<{ message: string }>('epos.refund', { id: r.id });
      onNotify(res.message, 'success');
      load();
    } catch (e) { onNotify(e instanceof Error ? e.message : String(e), 'error'); }
    finally { setBusy(false); }
  };

  return (
    <div className="flex h-full flex-col">
      <PageHeader title="E-POS cheklari" subtitle="E-POS orqali sotilgan va qaytarilgan fiskal cheklar — barcha firmalar">
        <div className="flex gap-2">
          <Button variant="primary" icon={importing ? Loader2 : Download} className={importing ? '[&>svg]:animate-spin' : ''} disabled={!!importing}
            onClick={() => void importFromCommunicator()} title="E-POS Communicator bazasidagi barcha cheklar (1C dan, Communicator oynasidan) — faqat o'qiladi">
            {importing ?? "Communicator'dan yuklash"}
          </Button>
          <Button icon={RotateCcw} onClick={load}>Yangilash</Button>
          <Button icon={ClipboardCopy} disabled={rows.length === 0} onClick={copyTable} title="Excel ga qo'yish uchun: har tovar alohida qator">Excel uchun nusxalash</Button>
        </div>
      </PageHeader>

      <div className="mb-3 grid grid-cols-3 gap-3">
        <Kpi title="Sotuv" count={sales.length} sum={saleSum} tone="text-emerald-700 dark:text-emerald-400" />
        <Kpi title="Qaytarish (vozvrat)" count={refunds.length} sum={refundSum} tone="text-red-600 dark:text-red-400" />
        <Kpi title="Sof tushum" count={rows.length} sum={saleSum - refundSum} />
      </div>

      <div className="mb-3 flex flex-wrap items-center gap-2">
        <select value={firm} onChange={(e) => setFirm(e.target.value)} className={cx(inputCls, 'w-72')} aria-label="Firma">
          <option value="">Barcha firmalar ({firms.length})</option>
          {firms.map(([f, n]) => <option key={f} value={f}>{f} — {n} ta chek</option>)}
        </select>
        <div className="relative">
          <Search className="pointer-events-none absolute left-2.5 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
          <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Chek №, fiskal belgi, tovar, MXIK, kod" className={cx(inputCls, 'w-72 pl-8')} />
        </div>
        <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} className={inputCls} aria-label="Sanadan" />
        <span className="text-slate-400">—</span>
        <input type="date" value={to} onChange={(e) => setTo(e.target.value)} className={inputCls} aria-label="Sanagacha" />
        <div className="flex rounded-lg border border-slate-200 p-0.5 text-sm dark:border-slate-700" role="radiogroup" aria-label="Turi">
          {([['all', 'Hammasi'], ['sale', 'Sotuv'], ['refund', 'Qaytarish']] as const).map(([k, label]) => (
            <button key={k} type="button" role="radio" aria-checked={kind === k} onClick={() => setKind(k)}
              className={cx('rounded-md px-3 py-1 font-medium', kind === k ? 'bg-brand-600 text-white' : 'text-slate-600 hover:bg-slate-100 dark:text-slate-300 dark:hover:bg-slate-800')}>
              {label}
            </button>
          ))}
        </div>
      </div>

      <SheetTable
        className="min-h-0 flex-1"
        size="lg"
        rows={rows}
        columns={columns}
        rowKey={(r) => r.id}
        selected={selected}
        onSelect={(r) => setSelected(r.id)}
        rowTone={(r) => (r.kind === 'refund' ? 'bad' : r.refundedBy ? 'warn' : undefined)}
        empty={<><Receipt className="mx-auto mb-2 h-6 w-6 text-slate-300" />E-POS orqali yaratilgan chek yo'q (yoki filtrga mos kelmadi).</>}
      />

      {/* Chek bosilganda — tovarlari alohida oynada */}
      {current && (
        <div className="fixed inset-0 z-50 grid place-items-center bg-slate-900/40 p-4 backdrop-blur-sm" onMouseDown={() => setSelected(null)}>
          <div role="dialog" aria-modal="true" aria-label={`Chek № ${current.receiptSeq}`} onMouseDown={(e) => e.stopPropagation()}
            className="flex select-text max-h-[94vh] w-[min(1600px,98vw)] flex-col rounded-2xl border border-slate-200 bg-white shadow-2xl dark:border-slate-700 dark:bg-slate-900">
            <div className="flex items-start gap-3 border-b border-slate-200 px-5 py-4 dark:border-slate-800">
              <div className="min-w-0 flex-1">
                <h2 className="text-lg font-semibold text-slate-900 dark:text-white">
                  {current.kind === 'refund' ? 'Qaytarish' : 'Sotuv'} cheki № {current.receiptSeq}
                  <span className="ml-2 align-middle">
                    {current.kind === 'refund' ? <Pill tone="bad">Qaytarish</Pill> : current.refundedBy ? <Pill tone="warn">Qaytarilgan</Pill> : <Pill tone="ok">Sotuv</Pill>}
                  </span>
                </h2>
                <div className="mt-1 grid grid-cols-2 gap-x-6 gap-y-0.5 text-sm text-slate-600 dark:text-slate-300 md:grid-cols-3">
                  <span><span className="text-slate-400">Firma:</span> <b>{current.firm || current.db}</b></span>
                  <span><span className="text-slate-400">STIR:</span> {current.inn || '—'}</span>
                  <span><span className="text-slate-400">Baza:</span> {current.db || '—'}</span>
                  <span><span className="text-slate-400">Sana:</span> {fmtTime(current.time)}</span>
                  <span><span className="text-slate-400">Fiskal modul:</span> {current.module || current.terminalId || '—'}</span>
                  <span><span className="text-slate-400">Fiskal belgi:</span> {current.fiscalSign}</span>
                  <span><span className="text-slate-400">To'lov:</span> karta</span>
                  <span><span className="text-slate-400">Jami:</span> <b>{formatMoney(current.total)} so'm</b></span>
                  {current.externalId && <span className="truncate" title={current.externalId}><span className="text-slate-400">1C hujjati:</span> {current.externalId}</span>}
                </div>
              </div>
              <button onClick={() => setSelected(null)} title="Yopish (Esc)" className="rounded-lg p-1.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700 dark:hover:bg-slate-800">
                <X className="h-5 w-5" />
              </button>
            </div>
            <div className="min-h-0 flex-1 overflow-hidden p-4">
              {current.legacy ? (
                <p className="text-sm text-slate-500">Bu eski yozuv: chek tovarlari saqlanmagan (jami {formatMoney(current.total)} so'm). «Communicator'dan yuklash» ni bosing — tovarlari to'ldiriladi.</p>
              ) : (
                <SheetTable className="max-h-[66vh]" size="lg" fit rows={current.items.map((x, i) => ({ ...x, i }))} columns={itemColumns}
                  rowKey={(x) => String(x.i)} empty="Tovarlar yo'q" />
              )}
            </div>
            <div className="flex flex-wrap justify-end gap-2 border-t border-slate-200 px-5 py-3 dark:border-slate-800">
              {current.qrUrl && <Button onClick={() => onCopy(current.qrUrl)}>QR havolasini nusxalash</Button>}
              {current.kind === 'sale' && !current.refundedBy && !current.legacy && (
                <Button icon={busy ? Loader2 : Undo2} className={busy ? '[&>svg]:animate-spin' : ''} disabled={busy} onClick={() => void refund(current)}
                  title="HAQIQIY qaytarish cheki yaratiladi (tasdiq so'raladi)">
                  Qaytarish (vozvrat)
                </Button>
              )}
              <Button variant="primary" onClick={() => setSelected(null)}>Yopish</Button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
