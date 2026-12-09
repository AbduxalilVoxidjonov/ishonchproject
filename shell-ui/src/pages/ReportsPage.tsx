import { useCallback, useEffect, useState } from 'react';
import { AlertTriangle, CheckCircle2, ClipboardCopy, FileUp, KeyRound, Loader2, Play, Send, FileText, FileSpreadsheet } from 'lucide-react';
import { bridge } from '../lib/bridge';
import { formatCell, monthRange, toTsv } from '../lib/format';
import type { BaseInfo, DocFormat, Integrations, OneCInfo, ReportTable, SavedFile } from '../lib/types';
import { findReportKind, type ReportTabId } from '../lib/reportKinds';
import { Button, Card, PageHeader, cx } from '../components/ui';
import { ConfirmDialog } from '../components/ConfirmDialog';

const toBase64 = (buf: ArrayBuffer) => {
  const bytes = new Uint8Array(buf);
  let bin = '';
  for (let i = 0; i < bytes.length; i += 0x8000) bin += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(bin);
};

/*
 * Har baza va hisobot uchun oxirgi natija shu yerda saqlanadi (dastur ochiq turganda): bazani almashtirib qaytganda hisobot
 * 1C dan qayta so'ralmaydi — oldingi jadval va davr o'z joyida turadi. «Shakllantirish» bosilsa — yangilanadi.
 */
type Saved = { table: ReportTable; range: { from: string; to: string }; account: string; party: string };
const saved = new Map<string, Saved>();
const infos = new Map<number, OneCInfo>();
const partyLists = new Map<number, string[]>();
/** «Excel fayl» serverdagi oxirgi olingan hisobotni saqlaydi — u qaysi baza/hisobotniki ekani. */
let lastRunKey: string | null = null;

/** Qaysi hisobot ochiqligini chap menyu tanlaydi (yo'nalishlar bo'yicha) — sahifaning o'zida tab yo'q. */
export function ReportsPage({ kind, selected, onOpenConnection, onCopy, onNotify }: {
  kind: ReportTabId;
  /** «1C ulanish» sozlamalarda turadi — shu bazaning kartasi ochiladi. */
  onOpenConnection: () => void;
  selected: BaseInfo | null;
  onCopy: (text: string) => void;
  onNotify: (text: string, tone: 'success' | 'error') => void;
}) {
  const [telegram, setTelegram] = useState(false);
  useEffect(() => { bridge.call<Integrations>('settings.get').then((i) => setTelegram(i.telegramConfigured && !!i.telegramChatId)).catch(() => undefined); }, []);
  const [file, setFile] = useState<File | null>(null);
  const [confirm, setConfirm] = useState<number[] | null>(null);
  const [writing, setWriting] = useState(false);
  const [range, setRange] = useState(() => monthRange(-1));
  const [table, setTable] = useState<ReportTable | null>(null);
  const [party, setParty] = useState('');
  const [parties, setParties] = useState<string[]>([]);
  const [saving, setSaving] = useState<DocFormat | null>(null);
  const [actTelegram, setActTelegram] = useState(false);
  const [account, setAccount] = useState('5010');
  const [compareSource, setCompareSource] = useState<'esf' | 'bank'>('esf');
  const [letterKind, setLetterKind] = useState<'reminder' | 'confirm'>('reminder');
  const [minAmount, setMinAmount] = useState('1000000');
  const [running, setRunning] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [info, setInfo] = useState<OneCInfo | null>(null);

  const key = selected ? `${selected.id}:${kind}` : '';
  const loadInfo = useCallback(async () => {
    if (!selected) return;
    try {
      const i = await bridge.call<OneCInfo>('onec.get', { id: selected.id });
      infos.set(selected.id, i);
      setInfo(i);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  }, [selected]);

  // Baza almashsa: ulanish holati va kontragentlar — saqlangani darrov, ulanish holati orqada yangilanadi
  useEffect(() => {
    setError(null);
    setInfo(selected ? infos.get(selected.id) ?? null : null);
    setParties(selected ? partyLists.get(selected.id) ?? [] : []);
    void loadInfo();
  }, [loadInfo]); // eslint-disable-line react-hooks/exhaustive-deps
  // Baza yoki hisobot almashsa — shu baza/hisobotning saqlangan natijasi qaytadi (bo'lmasa — bo'sh)
  useEffect(() => {
    const s = saved.get(key);
    setTable(s?.table ?? null);
    setFile(null);
    setError(null);
    if (s) { setRange(s.range); setAccount(s.account); setParty(s.party); } else setParty('');
  }, [key]);
  /** Natijani ko'rsatish va shu baza/hisobot uchun saqlab qo'yish. */
  const keep = (t: ReportTable) => {
    setTable(t);
    saved.set(key, { table: t, range, account, party });
    lastRunKey = key;
  };

  // Akt sverka uchun kontragentlar (qarzi borlar) — tab ochilganda bir marta
  useEffect(() => {
    if (kind !== 'act' || !selected || !info?.user || !info.hasPassword || parties.length > 0) return;
    const id = selected.id;
    bridge.call<string[]>('act.parties', { id, date: range.to }).then((p) => { partyLists.set(id, p); setParties(p); }).catch(() => undefined);
  }, [kind, selected, info, range.to, parties.length]);

  // Baza yo'nalish ochilganda o'rtadagi oynada tanlanadi — bu yerda alohida tanlash yo'q
  if (!selected) return null;

  const current = findReportKind(kind);
  const ready = info?.mode === 'web' || (!!info?.user && !!info?.hasPassword);

  const run = async (): Promise<boolean> => {
    setRunning(true);
    setError(null);
    try {
      if (kind === 'letters') {
        const f = await bridge.call<SavedFile>('letters.save', { id: selected.id, date: range.to, kind: letterKind, minAmount: Number(minAmount) || 0 });
        onNotify(`Saqlandi: ${f.name}`, 'success');
        return true;
      }
      if (kind === 'act') {
        if (!party.trim()) throw new Error('Kontragentni tanlang.');
        keep(await bridge.call<ReportTable>('act.run', { id: selected.id, from: range.from, to: range.to, party: party.trim() }));
        return true;
      }
      if (current.file) {
        if (!file) throw new Error('Faylni tanlang.');
        if (file.size > 20 * 1024 * 1024) throw new Error('Fayl juda katta (20 MB dan ortiq).');
        const content = toBase64(await file.arrayBuffer());
        if (current.file === 'compare') {
          keep(compareSource === 'bank'
            ? await bridge.call<ReportTable>('import.bankCompare', { id: selected.id, content })
            : await bridge.call<ReportTable>('import.esfCompare', { id: selected.id, content, fileName: file.name, from: range.from, to: range.to }));
          return true;
        }
        keep(await bridge.call<ReportTable>('import.bank', { id: selected.id, content }));
        return true;
      }
      const from = current.singleDate ? range.to : range.from;
      keep(await bridge.call<ReportTable>('report.run', { id: selected.id, kind, from, to: range.to, ...(kind === 'accountAnalysis' ? { account: account.trim() } : {}) }));
      return true;
    } catch (e) {
      setTable(null);
      saved.delete(key);
      setError(e instanceof Error ? e.message : String(e));
      return false;
    } finally {
      setRunning(false);
    }
  };

  const saveAct = async (format: DocFormat) => {
    setSaving(format);
    try {
      const f = await bridge.call<SavedFile>('act.save', { id: selected.id, from: range.from, to: range.to, party: party.trim(), format, telegram: actTelegram });
      onNotify(`Saqlandi: ${f.name}${f.sentToTelegram ? ' · Telegramga yuborildi' : ''}`, 'success');
    } catch (e) {
      onNotify(e instanceof Error ? e.message : String(e), 'error');
    } finally {
      setSaving(null);
    }
  };

  return (
    <div className="flex h-full flex-col">
      <PageHeader title={current.title} subtitle={`${selected.firm} · ${selected.db} — ${current.hint}`}>
        <Button icon={KeyRound} onClick={onOpenConnection} title="Sozlamalar → 1C bazalari">
          1C ulanish {ready ? <CheckCircle2 className="h-4 w-4 text-emerald-500" /> : <AlertTriangle className="h-4 w-4 text-amber-500" />}
        </Button>
      </PageHeader>

      <Card className="mb-4 p-4">
        <div className="flex flex-wrap items-end gap-4">
          {current.file === 'compare' && (
            <>
              <div className="text-sm">
                <div className="mb-1.5 text-xs font-medium text-slate-500">Nima bilan</div>
                <div className="flex rounded-lg border border-slate-200 p-0.5 dark:border-slate-700" role="radiogroup">
                  {([['esf', 'Soliq ESF'], ['bank', 'Bank ko\'chirmasi']] as const).map(([v, label]) => (
                    <button key={v} type="button" role="radio" aria-checked={compareSource === v} onClick={() => { setCompareSource(v); setFile(null); setTable(null); }}
                      className={cx('rounded-md px-3 py-1.5 font-medium', compareSource === v ? 'bg-brand-600 text-white' : 'text-slate-600 hover:bg-slate-100 dark:text-slate-300 dark:hover:bg-slate-800')}>
                      {label}
                    </button>
                  ))}
                </div>
              </div>
              {compareSource === 'esf' && (
                <>
                  <label className="text-sm">
                    <div className="mb-1.5 text-xs font-medium text-slate-500">Dan</div>
                    <input type="date" value={range.from} onChange={(e) => setRange((r) => ({ ...r, from: e.target.value }))} className={inputCls} />
                  </label>
                  <label className="text-sm">
                    <div className="mb-1.5 text-xs font-medium text-slate-500">Gacha</div>
                    <input type="date" value={range.to} onChange={(e) => setRange((r) => ({ ...r, to: e.target.value }))} className={inputCls} />
                  </label>
                </>
              )}
            </>
          )}
          {current.file ? (
            <label className="text-sm">
              <div className="mb-1.5 text-xs font-medium text-slate-500">
                {current.file === 'compare' && compareSource === 'esf' ? 'Hisob-fakturalar eksporti (my.soliq.uz / Didox: Excel yoki CSV)' : 'Bank-klient fayli (1C ga eksport)'}
              </div>
              <input key={current.id + compareSource} type="file" accept={current.file === 'compare' && compareSource === 'esf' ? '.xlsx,.xls,.csv' : '.txt,.1c,.dat'} onChange={(e) => { setFile(e.target.files?.[0] ?? null); setTable(null); }}
                className="block text-sm text-slate-600 file:mr-3 file:rounded-lg file:border-0 file:bg-brand-50 file:px-3 file:py-2 file:text-sm file:font-medium file:text-brand-700 hover:file:bg-brand-100 dark:text-slate-300 dark:file:bg-brand-500/15 dark:file:text-brand-300" />
            </label>
          ) : (
            <>
          {kind === 'act' && (
              <label className="text-sm">
                <div className="mb-1.5 text-xs font-medium text-slate-500">Kontragent</div>
                <input list="act-parties" value={party} onChange={(e) => setParty(e.target.value)} className={cx(inputCls, 'w-72')}
                  placeholder={parties.length ? `${parties.length} ta — yozing yoki tanlang` : '1C dagi nomi (masalan Green Market)'} maxLength={300} />
                <datalist id="act-parties">{parties.map((p) => <option key={p} value={p} />)}</datalist>
              </label>
            )}
          {kind === 'letters' && (
            <>
              <label className="text-sm">
                <div className="mb-1.5 text-xs font-medium text-slate-500">Xat turi</div>
                <select value={letterKind} onChange={(e) => setLetterKind(e.target.value as 'reminder' | 'confirm')} className={inputCls}>
                  <option value="reminder">Qarz eslatmasi (debitorlarga)</option>
                  <option value="confirm">Qoldiqni tasdiqlash akti (hammaga)</option>
                </select>
              </label>
              <label className="text-sm">
                <div className="mb-1.5 text-xs font-medium text-slate-500">Summadan katta (so'm)</div>
                <input type="number" min={0} value={minAmount} onChange={(e) => setMinAmount(e.target.value)} className={cx(inputCls, 'w-36')} />
              </label>
            </>
          )}
          {kind === 'accountAnalysis' && (
            <label className="text-sm">
              <div className="mb-1.5 text-xs font-medium text-slate-500">Hisob</div>
              <input value={account} onChange={(e) => setAccount(e.target.value)} className={cx(inputCls, 'w-28')} placeholder="5010" maxLength={20} />
            </label>
          )}
          {!current.singleDate && (
              <label className="text-sm">
                <div className="mb-1.5 text-xs font-medium text-slate-500">Dan</div>
                <input type="date" value={range.from} onChange={(e) => setRange((r) => ({ ...r, from: e.target.value }))} className={inputCls} />
              </label>
            )}
            <label className="text-sm">
              <div className="mb-1.5 text-xs font-medium text-slate-500">{current.singleDate ? 'Sana holatiga' : 'Gacha'}</div>
              <input type="date" value={range.to} onChange={(e) => setRange((r) => ({ ...r, to: e.target.value }))} className={inputCls} />
            </label>
            <div className="flex gap-1">
              <Button variant="ghost" onClick={() => setRange(monthRange(0))}>Joriy oy</Button>
              <Button variant="ghost" onClick={() => setRange(monthRange(-1))}>O'tgan oy</Button>
            </div>
            </>
          )}
          <Button variant="primary" icon={running ? Loader2 : Play} onClick={() => void run()}
            disabled={running || !ready || (current.file ? !file : !range.to || (!current.singleDate && !range.from)) || (kind === 'act' && !party.trim())
              || (kind === 'accountAnalysis' && !/^[0-9A-Za-z]{1,6}(\.[0-9A-Za-z]{1,4}){0,3}$/.test(account.trim()))}
            className={cx('ml-auto', running && '[&>svg]:animate-spin')}>
            {running ? 'Olinmoqda…' : current.file === 'compare' ? 'Solishtirish' : current.file ? 'Ko\'rib chiqish' : kind === 'letters' ? 'Word yaratish' : 'Shakllantirish'}
          </Button>
        </div>
        {!ready && (
          <p className="mt-3 text-sm text-amber-700 dark:text-amber-400">
            Avval <button type="button" onClick={onOpenConnection} className="font-medium underline underline-offset-2">Sozlamalar → 1C bazalari</button> da shu baza uchun login va parolni kiriting.
          </p>
        )}
      </Card>

      {error && (
        <div className="mb-4 flex items-start gap-3 rounded-xl border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800 dark:border-red-500/30 dark:bg-red-950/50 dark:text-red-200">
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" /> <span>{error}</span>
        </div>
      )}

      {/* Qoralama yaratish uchun fayl kerak — saqlangan natija qaytganda fayl qayta tanlanadi */}
      {table && file && current.file === 'bank' && (() => {
        const ready = table.rows.filter((r) => r._ready === true && typeof r._line === 'number').map((r) => r._line as number);
        if (ready.length === 0) return null;
        return (
          <div className="mb-3 flex flex-wrap items-center gap-3 rounded-xl border border-brand-200 bg-brand-50 px-4 py-3 text-sm text-brand-900 dark:border-brand-500/30 dark:bg-brand-500/10 dark:text-brand-200">
            <span>Kontragenti 1C da topilgan <b>{ready.length}</b> ta to'lov uchun hujjat yaratish mumkin. Hujjatlar <b>o'tkazilmagan</b> (qoralama) bo'ladi.</span>
            <Button variant="primary" icon={writing ? Loader2 : FileUp} disabled={writing} className="ml-auto" onClick={() => setConfirm(ready)}>
              1C da qoralama yaratish ({ready.length} ta)
            </Button>
          </div>
        );
      })()}

      {confirm && (
        <ConfirmDialog
          title={`1C ga ${confirm.length} ta hujjat yoziladi`}
          confirmText="Ha, yaratish"
          onCancel={() => setConfirm(null)}
          onConfirm={() => {
            const lines = confirm;
            setConfirm(null);
            void (async () => {
              if (!file) return;
              setWriting(true);
              setError(null);
              try {
                keep(await bridge.call<ReportTable>('import.bankCreate', { id: selected.id, content: toBase64(await file.arrayBuffer()), lines }));
                onNotify('1C ga yozish tugadi — natijani tekshiring', 'success');
              } catch (e) {
                setError(e instanceof Error ? e.message : String(e));
              } finally {
                setWriting(false);
              }
            })();
          }}
        >
          <p>Baza: <b>{selected.firm} · {selected.db}</b></p>
          <p>Kirimlar — «Поступление на расчетный счет», chiqimlar — «Списание с расчетного счета». Maydonlar shu turdagi oxirgi hujjatdan olinadi.</p>
          <p>Hujjatlar <b>o'tkazilmaydi</b>: 1C da ochib, shartnoma va QQS ni tekshirib, o'zingiz «Провести» qilasiz. Allaqachon kiritilgan to'lovlar qayta yaratilmaydi.</p>
        </ConfirmDialog>
      )}

      {kind === 'act' && table && (
        <div className="mb-3 flex flex-wrap items-center gap-3 rounded-xl border border-slate-200 bg-white px-4 py-3 text-sm dark:border-slate-800 dark:bg-slate-900">
          <span className="text-slate-600 dark:text-slate-300">Imzo uchun hujjat: chap tomon — bizning ma'lumot, o'ng tomon — kontragent to'ldiradi.</span>
          {telegram && (
            <label className="ml-auto flex items-center gap-2 text-slate-600 dark:text-slate-300">
              <input type="checkbox" checked={actTelegram} onChange={(e) => setActTelegram(e.target.checked)} className="h-4 w-4 accent-brand-600" /> Telegramga ham
            </label>
          )}
          <Button icon={saving === 'docx' ? Loader2 : FileText} disabled={saving !== null} className={telegram ? '' : 'ml-auto'} onClick={() => void saveAct('docx')}>Word</Button>
          <Button icon={saving === 'xlsx' ? Loader2 : FileSpreadsheet} disabled={saving !== null} onClick={() => void saveAct('xlsx')}>Excel</Button>
        </div>
      )}

      {table && (
        <ReportView
          table={table}
          onCopy={() => onCopy(toTsv(table))}
          onExcel={async () => {
            try {
              // Saqlangan (eski) natija ko'rsatilayotgan bo'lsa — serverdagi oxirgisi boshqa hisobotniki: avval shu hisobot qayta olinadi
              if (lastRunKey !== key) {
                if (current.file) throw new Error('Excel uchun faylni qayta tanlab, natijani qayta oling.');
                if (!(await run())) return;
              }
              const f = await bridge.call<SavedFile>('report.excel');
              onNotify(`Saqlandi: ${f.name}`, 'success');
            } catch (e) { onNotify(e instanceof Error ? e.message : String(e), 'error'); }
          }}
          onTelegram={telegram ? async () => {
            try {
              await bridge.call('telegram.send', { title: `${table.title} — ${selected.firm}`, text: telegramSummary(table), tsv: toTsv(table) });
              onNotify('Telegramga yuborildi', 'success');
            } catch (e) { onNotify(e instanceof Error ? e.message : String(e), 'error'); }
          } : undefined}
        />
      )}
      {!table && !error && !running && ready && (
        <div className="grid flex-1 place-items-center text-sm text-slate-400">
          {kind === 'act' ? 'Kontragent va davrni tanlab, «Shakllantirish» ni bosing.' : 'Hisobot va davrni tanlab, «Shakllantirish» ni bosing.'}
        </div>
      )}
    </div>
  );
}

const inputCls =
  'h-9 rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:[color-scheme:dark] dark:focus:ring-brand-500/20';

/** Telegram xabari: sarlavha osti, jami va izohlar (jadvalning o'zi CSV fayl bo'lib boradi). */
function telegramSummary(t: ReportTable): string {
  const lines = [t.subtitle, `${t.rows.length} qator`];
  if (t.totals) {
    for (const c of t.columns) {
      const v = t.totals[c.key];
      if (c.kind === 'money' && typeof v === 'number') lines.push(`${c.title}: ${formatCell(c, v) || '0,00'}`);
    }
  }
  return [...lines, '', ...t.notes.map((n) => '• ' + n)].join('\n');
}

export function ReportView({ table, onCopy, onExcel, onTelegram }: { table: ReportTable; onCopy: () => void; onExcel: () => Promise<void>; onTelegram?: () => Promise<void> }) {
  const [sending, setSending] = useState(false);
  const numeric = (k: string) => table.columns.find((c) => c.key === k)?.kind === 'money';
  return (
    <Card className="flex min-h-0 flex-1 flex-col overflow-hidden">
      <div className="flex flex-wrap items-center gap-3 border-b border-slate-200 px-4 py-3 dark:border-slate-800">
        <div>
          <h2 className="font-semibold text-slate-900 dark:text-white">{table.title}</h2>
          <p className="text-xs text-slate-500">{table.subtitle} · {table.rows.length} qator</p>
        </div>
        <Button icon={ClipboardCopy} onClick={onCopy} className="ml-auto" title="Jadvalni nusxalab, Excel'ga qo'yish (Ctrl+V)">Nusxalash</Button>
        <Button icon={FileSpreadsheet} onClick={() => void onExcel()} title="Hujjatlar\Ishonch\Hisobotlar ga .xlsx fayl sifatida saqlash">Excel fayl</Button>
        {onTelegram && (
          <Button icon={sending ? Loader2 : Send} disabled={sending} title="Jami va izohlar xabar, jadval CSV fayl bo'lib boradi"
            onClick={() => { setSending(true); void onTelegram().finally(() => setSending(false)); }}>
            Telegramga
          </Button>
        )}
      </div>
      <div className="min-h-0 flex-1 overflow-auto">
        <table className="w-full border-collapse text-sm">
          <thead className="sticky top-0 z-10 bg-slate-50 text-xs font-semibold text-slate-500 dark:bg-slate-900 dark:text-slate-400">
            <tr>
              {table.columns.map((c) => (
                <th key={c.key} className={cx('whitespace-nowrap border-b border-slate-200 px-3 py-2.5 dark:border-slate-800', numeric(c.key) ? 'text-right' : 'text-left')}>
                  {c.title}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {table.rows.map((r, i) => (
              <tr key={i} className={cx('border-b border-slate-100 dark:border-slate-800/70', r._tone === 'warn' ? 'bg-amber-50 dark:bg-amber-500/10' : 'hover:bg-slate-50 dark:hover:bg-slate-800/40')}>
                {table.columns.map((c) => {
                  const v = r[c.key];
                  return (
                    <td key={c.key} className={cx('px-3 py-2', numeric(c.key) ? 'whitespace-nowrap text-right tabular-nums' : '',
                      typeof v === 'number' && v < 0 ? 'text-red-600 dark:text-red-400' : 'text-slate-700 dark:text-slate-200')}>
                      {formatCell(c, v)}
                    </td>
                  );
                })}
              </tr>
            ))}
            {table.rows.length === 0 && (
              <tr><td colSpan={table.columns.length} className="p-8 text-center text-slate-500">Bu davrda ma'lumot yo'q.</td></tr>
            )}
          </tbody>
          {table.totals && (
            <tfoot className="sticky bottom-0 bg-slate-100 font-semibold dark:bg-slate-800">
              <tr>
                {table.columns.map((c) => (
                  <td key={c.key} className={cx('px-3 py-2.5 text-slate-900 dark:text-white', numeric(c.key) && 'whitespace-nowrap text-right tabular-nums')}>
                    {formatCell(c, table.totals![c.key])}
                  </td>
                ))}
              </tr>
            </tfoot>
          )}
        </table>
      </div>
      {table.notes.length > 0 && (
        <div className="border-t border-slate-200 px-4 py-2.5 text-xs text-slate-500 dark:border-slate-800">
          {table.notes.map((n, i) => <p key={i}>• {n}</p>)}
        </div>
      )}
    </Card>
  );
}
