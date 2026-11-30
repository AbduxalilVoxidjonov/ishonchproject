import { useCallback, useEffect, useMemo, useState } from 'react';
import { Ban, ClipboardCopy, RotateCcw, Search, Trash2, X } from 'lucide-react';
import { bridge } from '../lib/bridge';
import { formatDate } from '../lib/format';
import type { UnsellableCode } from '../lib/types';
import { Button, Card, PageHeader, cx } from '../components/ui';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { SheetTable, type SheetColumn } from '../components/SheetTable';

const inputCls =
  'h-9 rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:[color-scheme:dark] dark:focus:ring-brand-500/20';

const fmtTime = (t: string) => `${formatDate(t.slice(0, 10))} ${t.slice(11, 16)}`;
const showCode = (c: string) => c.replace(/[\u0000-\u001f]/g, '␝'); // GS ajratuvchi ko'rinadigan belgi bilan

/** Sabab turi: my.soliq.uz javobidan. */
type Kind = 'sold' | 'stir' | 'missing' | 'other';
const kindOf = (reason: string): Kind =>
  /sotilgan|chakana|чакана|розн/i.test(reason) ? 'sold'
    : /boshqa STIR/i.test(reason) ? 'stir'
      : /topilmadi|не найден|mavjud emas|не существует/i.test(reason) ? 'missing'
        : 'other';
const kinds: { id: Kind; title: string; hint: string; tone: string; pill: string }[] = [
  { id: 'sold', title: 'Sotilgan', hint: 'chakana sotilgan — qayta sotib bo\'lmaydi', tone: 'text-red-600 dark:text-red-400',
    pill: 'bg-red-50 text-red-700 dark:bg-red-500/15 dark:text-red-300' },
  { id: 'stir', title: 'Boshqa STIR', hint: 'firmangiz kod tarixida yo\'q', tone: 'text-amber-600 dark:text-amber-400',
    pill: 'bg-amber-50 text-amber-800 dark:bg-amber-500/15 dark:text-amber-300' },
  { id: 'missing', title: 'Topilmadi', hint: 'my.soliq.uz da kod yo\'q', tone: 'text-sky-600 dark:text-sky-400',
    pill: 'bg-sky-50 text-sky-700 dark:bg-sky-500/15 dark:text-sky-300' },
  { id: 'other', title: 'Boshqa sabab', hint: 'boshqa IKPU va h.k.', tone: 'text-slate-600 dark:text-slate-300',
    pill: 'bg-slate-100 text-slate-700 dark:bg-slate-700/60 dark:text-slate-200' },
];
const kindInfo = (k: Kind) => kinds.find((x) => x.id === k)!;
/** Sabab filtri uchun: STIR raqamlari olib tashlanadi — «boshqa STIR da (308060743, Улгуржи савдо)» → «boshqa STIR da (Улгуржи савдо)». */
const reasonGroup = (r: string) => r.replace(/\b\d{9,14}\b,?\s*/g, '').replace(/\(\s*\)/g, '').replace(/\s+/g, ' ').trim() || r;

/**
 * «Sotilmaydigan kodlar»: barcha bazalardan yig'ilgan, my.soliq.uz rad etgan markirovka kodlari (Marking/UnsellableStore) —
 * har kod alohida qatorda, yonida firma, sklad, mahsulot, sabab va vaqt. Firma tanlash, qidiruv (kod, mahsulot, sklad,
 * STIR), sabab turi bo'yicha ko'rsatkichlar (bosilsa — filtr). Qator bosilsa tanlanadi: tanlanganlarni (yoki ro'yxatdagi
 * hammasini) nusxalash, Excel ga nusxalash, ro'yxatdan o'chirish.
 */
export function UnsellablePage({ onCopy, onNotify }: { onCopy: (text: string) => void; onNotify: (text: string, tone: 'success' | 'error') => void }) {
  const [all, setAll] = useState<UnsellableCode[]>([]);
  const [firm, setFirm] = useState('');
  const [query, setQuery] = useState('');
  const [kind, setKind] = useState<Kind | ''>('');
  const [reason, setReason] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [confirm, setConfirm] = useState<UnsellableCode[] | null>(null);

  const load = useCallback(() => {
    bridge.call<UnsellableCode[]>('unsellable.list').then(setAll).catch((e) => onNotify(e instanceof Error ? e.message : String(e), 'error'));
  }, [onNotify]);
  useEffect(() => { load(); return bridge.on('unsellable.changed', load); }, [load]);

  // Firma ro'yxati — kodlar soni bilan
  const firms = useMemo(() => {
    const m = new Map<string, number>();
    for (const c of all) if (c.firm) m.set(c.firm, (m.get(c.firm) ?? 0) + 1);
    return [...m.entries()].sort((a, b) => a[0].localeCompare(b[0], 'uz'));
  }, [all]);

  // Firma, sana va qidiruv bo'yicha (sabab filtrisiz) — ko'rsatkichlar va sabablar ro'yxati shu to'plamdan
  const scoped = useMemo(() => {
    const q = query.trim().toLocaleLowerCase('uz');
    return all.filter((c) => (!firm || c.firm === firm)
      && (!from || c.time.slice(0, 10) >= from) && (!to || c.time.slice(0, 10) <= to)
      && (!q || [c.firm, c.inn, c.warehouse, c.name, c.product, c.code, c.db, c.reason].some((v) => v.toLocaleLowerCase('uz').includes(q))));
  }, [all, firm, query, from, to]);
  // Sabablar ro'yxati — kodlar soni bilan (ko'pi tepada)
  const reasons = useMemo(() => {
    const m = new Map<string, number>();
    for (const c of scoped) { const g = reasonGroup(c.reason); m.set(g, (m.get(g) ?? 0) + 1); }
    return [...m.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0], 'uz'));
  }, [scoped]);
  const counts = useMemo(() => {
    const r: Record<Kind, number> = { sold: 0, stir: 0, missing: 0, other: 0 };
    for (const c of scoped) r[kindOf(c.reason)]++;
    return r;
  }, [scoped]);
  // Eng yangisi tepada
  const rows = useMemo(() => scoped
    .filter((c) => (!kind || kindOf(c.reason) === kind) && (!reason || reasonGroup(c.reason) === reason))
    .sort((a, b) => b.time.localeCompare(a.time)), [scoped, kind, reason]);

  const codeKey = (c: UnsellableCode) => `${c.inn}|${c.db}|${c.code}`;
  // Filtr o'zgarsa — ko'rinmay qolgan tanlovlar tashlanadi
  useEffect(() => {
    setPicked((p) => {
      if (p.size === 0) return p;
      const visible = new Set(rows.map(codeKey));
      const n = new Set([...p].filter((k) => visible.has(k)));
      return n.size === p.size ? p : n;
    });
  }, [rows]);
  const chosen = picked.size > 0 ? rows.filter((c) => picked.has(codeKey(c))) : rows;
  const toggle = (c: UnsellableCode) => setPicked((p) => { const n = new Set(p); const k = codeKey(c); if (n.has(k)) n.delete(k); else n.add(k); return n; });
  const allPicked = rows.length > 0 && picked.size === rows.length;

  const remove = async (list: UnsellableCode[]) => {
    try {
      await bridge.call('unsellable.remove', { items: list.map((c) => ({ inn: c.inn, db: c.db, code: c.code })) });
      onNotify(`${list.length} ta kod o'chirildi`, 'success');
      setPicked(new Set());
      load();
    } catch (e) { onNotify(e instanceof Error ? e.message : String(e), 'error'); }
  };

  const copyExcel = () => {
    const head = ['Markirovka kodi', 'Mahsulot (1C)', 'my.soliq.uz dagi nomi', 'Firma', 'STIR', 'Sklad', 'Sabab', 'Vaqt', 'Baza'];
    const lines = [head.join('\t'), ...chosen.map((c) => [showCode(c.code), c.name, c.product, c.firm, c.inn, c.warehouse, c.reason, fmtTime(c.time), c.db].join('\t'))];
    onCopy(lines.join('\r\n'));
  };

  const columns: SheetColumn<UnsellableCode>[] = [
    {
      key: 'pick', title: '', width: 40,
      cell: (c) => <input type="checkbox" className="accent-brand-600" aria-label="Tanlash" checked={picked.has(codeKey(c))} onChange={() => toggle(c)} onClick={(e) => e.stopPropagation()} />,
    },
    { key: 'code', title: 'Markirovka kodi', width: '24%', cell: (c) => <span className="block select-text break-all font-mono text-xs leading-snug">{showCode(c.code)}</span> },
    {
      key: 'name', title: 'Mahsulot',
      cell: (c) => (
        <span className="block">
          {c.name || '—'}
          {c.product && c.product !== c.name && <span className="block text-xs text-slate-400" title="my.soliq.uz dagi nomi">{c.product}</span>}
        </span>
      ),
    },
    {
      key: 'firm', title: 'Firma', width: '17%',
      cell: (c) => (
        <span className="block min-w-0" title={c.inn ? `${c.firm} · STIR ${c.inn}` : c.firm}>
          <span className="block truncate font-medium">{c.firm || '—'}</span>
          {c.inn && <span className="block truncate text-xs text-slate-400">STIR {c.inn}</span>}
        </span>
      ),
    },
    { key: 'wh', title: 'Sklad / baza', width: '11%', cell: (c) => <span className="block" title={c.warehouse}>{c.warehouse || '—'}<span className="block text-xs text-slate-400">{c.db}</span></span> },
    {
      key: 'reason', title: 'Sabab', width: '13%',
      cell: (c) => <span className={cx('inline-block rounded-full px-2.5 py-0.5 text-[13px] font-medium', kindInfo(kindOf(c.reason)).pill)}>{c.reason}</span>,
    },
    { key: 'time', title: 'Qachon', width: 135, cell: (c) => <span className="whitespace-nowrap">{fmtTime(c.time)}</span> },
  ];

  return (
    <div className="flex h-full flex-col">
      <PageHeader title="Sotib bo'lmaydigan markirovkalar" subtitle="Barcha bazalardan: my.soliq.uz rad etgan kodlar — markirovkali chekka olinmaydi">
        <Button icon={RotateCcw} onClick={load}>Yangilash</Button>
      </PageHeader>

      {/* Sabab turlari — bosilsa shu bo'yicha filtr */}
      <div className="mb-3 grid grid-cols-2 gap-3 md:grid-cols-5">
        <button type="button" onClick={() => setKind('')} className="text-left">
          <Card className={cx('px-4 py-3 transition-shadow hover:shadow-md', kind === '' && 'ring-2 ring-brand-500')}>
            <div className="text-xs font-medium text-slate-500">Jami kodlar</div>
            <div className="mt-1 text-xl font-semibold tabular-nums text-slate-900 dark:text-white">{scoped.length}</div>
            <div className="truncate text-xs text-slate-400">{firm || 'barcha firmalar'}</div>
          </Card>
        </button>
        {kinds.map((k) => (
          <button key={k.id} type="button" onClick={() => setKind(kind === k.id ? '' : k.id)} className="text-left" title={k.hint}>
            <Card className={cx('px-4 py-3 transition-shadow hover:shadow-md', kind === k.id && 'ring-2 ring-brand-500')}>
              <div className="text-xs font-medium text-slate-500">{k.title}</div>
              <div className={cx('mt-1 text-xl font-semibold tabular-nums', k.tone)}>{counts[k.id]}</div>
              <div className="truncate text-xs text-slate-400">{k.hint}</div>
            </Card>
          </button>
        ))}
      </div>

      <div className="mb-3 flex flex-wrap items-center gap-2">
        <select value={firm} onChange={(e) => setFirm(e.target.value)} className={cx(inputCls, 'w-72')} aria-label="Firma">
          <option value="">Barcha firmalar ({firms.length})</option>
          {firms.map(([f, n]) => <option key={f} value={f}>{f} — {n} ta kod</option>)}
        </select>
        <div className="relative">
          <Search className="pointer-events-none absolute left-2.5 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
          <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Markirovka kodi, mahsulot, sklad yoki STIR" className={cx(inputCls, 'w-96 pl-8')} />
        </div>
        <select value={reason} onChange={(e) => setReason(e.target.value)} className={cx(inputCls, 'w-72')} aria-label="Sabab">
          <option value="">Barcha sabablar ({reasons.length})</option>
          {reason && !reasons.some(([r]) => r === reason) && <option value={reason}>{reason} — 0 ta</option>}
          {reasons.map(([r, n]) => <option key={r} value={r}>{r} — {n} ta</option>)}
        </select>
        <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} className={inputCls} aria-label="Sanadan" title="Sanadan" />
        <span className="text-slate-400">—</span>
        <input type="date" value={to} onChange={(e) => setTo(e.target.value)} className={inputCls} aria-label="Sanagacha" title="Sanagacha" />
        {(firm || query || kind || reason || from || to) && (
          <Button icon={X} onClick={() => { setFirm(''); setQuery(''); setKind(''); setReason(''); setFrom(''); setTo(''); }}>Filtrni tozalash</Button>
        )}
      </div>

      {/* Tanlov va amallar */}
      <div className="mb-2 flex flex-wrap items-center gap-2 text-sm">
        <label className="flex items-center gap-2 text-slate-600 dark:text-slate-300">
          <input type="checkbox" className="accent-brand-600" checked={allPicked} disabled={rows.length === 0}
            onChange={(e) => setPicked(e.target.checked ? new Set(rows.map(codeKey)) : new Set())} />
          Hammasini tanlash
        </label>
        <span className="text-slate-500">
          Ro'yxatda <b>{rows.length}</b> ta kod{picked.size > 0 && <> · tanlangan <b>{picked.size}</b></>}
        </span>
        <div className="ml-auto flex gap-2">
          <Button icon={ClipboardCopy} disabled={chosen.length === 0} onClick={() => onCopy(chosen.map((c) => c.code).join('\r\n'))}
            title={picked.size > 0 ? 'Tanlangan kodlar' : 'Ro\'yxatdagi barcha kodlar'}>
            Kodlarni nusxalash ({chosen.length})
          </Button>
          <Button icon={ClipboardCopy} disabled={chosen.length === 0} onClick={copyExcel} title="Excel ga qo'yish uchun: kod, mahsulot, firma, sklad, sabab, vaqt">
            Excel uchun ({chosen.length})
          </Button>
          <Button icon={Trash2} disabled={chosen.length === 0} onClick={() => setConfirm(chosen)} title="Faqat shu umumiy ro'yxatdan o'chadi">
            O'chirish ({chosen.length})
          </Button>
        </div>
      </div>

      <SheetTable
        className="min-h-0 flex-1 select-text"
        size="lg"
        fit
        minWidth={900}
        rows={rows}
        columns={columns}
        rowKey={codeKey}
        onSelect={(c) => { if (!window.getSelection()?.toString()) toggle(c); }}
        rowTone={(c) => (picked.has(codeKey(c)) ? 'picked' : undefined)}
        empty={<><Ban className="mx-auto mb-2 h-6 w-6 text-slate-300" />{all.length === 0 ? 'Sotib bo\'lmaydigan kod yo\'q.' : 'Filtrga mos kod yo\'q.'}</>}
      />

      {confirm && (
        <ConfirmDialog title={`${confirm.length} ta kod ro'yxatdan o'chirilsinmi?`} confirmText="Ha, o'chirish"
          onCancel={() => setConfirm(null)} onConfirm={() => { const l = confirm; setConfirm(null); void remove(l); }}>
          <p>Kodlar faqat shu umumiy ro'yxatdan o'chadi. Markirovka panelining o'z xato bazasiga ta'sir qilmaydi.</p>
        </ConfirmDialog>
      )}
    </div>
  );
}
