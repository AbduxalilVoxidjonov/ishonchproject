import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { CheckCircle2, ChevronDown, Cpu, Loader2, PlugZap, Save, Search, ShieldCheck, X } from 'lucide-react';
import { bridge } from '../lib/bridge';
import type { BaseInfo, OneCInfo, OneCMode, OneCTest } from '../lib/types';
import { Button, Card, cx } from './ui';
import { readConnected, writeConnected } from '../lib/connectedBases';

/*
 * Sozlamalar → «1C bazalari»: bitta karta, ikki ustun. Chapda — barcha bazalar (tepada ulanganlari), o'ngda — tanlangan bazaning
 * 1C ulanishi ixcham shaklda. Uzun tushuntirishlar «Qo'shimcha» ichida yig'ilgan turadi.
 */


const modes: [OneCMode, string, string][] = [
  ['auto', 'Avtomatik', 'Avval COM, ishlamasa — OData.'],
  ['com', 'COM', 'Shu kompyuterdagi 1C platformasi orqali (tezroq).'],
  ['odata', 'OData', 'Veb-server orqali — bazada OData nashr qilingan bo\'lishi kerak.'],
  ['web', '1C oynasi', '1C ga o\'zingiz kirasiz, login saqlanmaydi. Sekinroq, hozircha faqat ОСВ.'],
];
const modeShort: Record<OneCMode, string> = { auto: 'Avtomatik', com: 'COM', odata: 'OData', web: '1C oynasi' };

const inputCls =
  'h-9 w-full rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:focus:ring-brand-500/20';

function Chip({ tone = 'muted', children }: { tone?: 'ok' | 'warn' | 'bad' | 'muted'; children: ReactNode }) {
  return (
    <span className={cx('inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11px] font-medium',
      tone === 'ok' ? 'bg-brand-50 text-brand-700 dark:bg-brand-500/15 dark:text-brand-300'
        : tone === 'warn' ? 'bg-amber-50 text-amber-800 dark:bg-amber-500/15 dark:text-amber-300'
          : tone === 'bad' ? 'bg-red-50 text-red-700 dark:bg-red-500/15 dark:text-red-300'
            : 'bg-slate-100 text-slate-600 dark:bg-slate-800 dark:text-slate-300')}>
      {children}
    </span>
  );
}

function Field({ label, children, className }: { label: ReactNode; children: ReactNode; className?: string }) {
  return (
    <label className={cx('block text-sm', className)}>
      <span className="mb-1 block text-xs font-medium text-slate-500">{label}</span>
      {children}
    </label>
  );
}

export function OneCConnections({ bases, selected, focus, mac }: { bases: BaseInfo[]; selected: BaseInfo | null; focus: number | null; mac: boolean }) {
  // Ulangan (sozlangan) bazalar ro'yxati — shu kompyuterda eslab qolinadi
  const [ids, setIds] = useState<number[]>(readConnected);
  const [active, setActive] = useState<number | null>(() => focus ?? selected?.id ?? readConnected()[0] ?? null);
  const [q, setQ] = useState('');
  const [checked, setChecked] = useState<Set<number>>(new Set());
  const toggle = (list: number[], on: boolean) => setChecked((c) => { const n = new Set(c); list.forEach((i) => (on ? n.add(i) : n.delete(i))); return n; });
  const save = (next: number[]) => { setIds(next); writeConnected(next); };

  const list = useMemo(() => {
    const t = q.trim().toLocaleLowerCase('uz');
    const hit = (b: BaseInfo) => !t || [b.firm, b.db, b.inn, b.server].some((v) => v.toLocaleLowerCase('uz').includes(t));
    const added = ids.map((id) => bases.find((b) => b.id === id)).filter((b): b is BaseInfo => !!b && hit(b));
    const rest = bases.filter((b) => !ids.includes(b.id) && hit(b));
    return { added, rest };
  }, [bases, ids, q]);
  const current = bases.find((b) => b.id === active) ?? null;

  const row = (b: BaseInfo, on: boolean) => {
    const hl = active === b.id && checked.size === 0;
    const ck = checked.has(b.id);
    return (
      <div key={b.id}
        className={cx('group flex items-center gap-2.5 rounded-lg px-2.5 py-2 transition-colors',
          hl ? 'bg-brand-600 text-white' : ck ? 'bg-brand-50 dark:bg-brand-500/10' : 'hover:bg-slate-100 dark:hover:bg-slate-800')}>
        <input type="checkbox" checked={ck} onChange={(e) => toggle([b.id], e.target.checked)} title="Belgilab, bir nechtasiga umumiy login qo'yish"
          className="h-4 w-4 shrink-0 cursor-pointer rounded accent-brand-600" />
        <button onClick={() => { setActive(b.id); setChecked(new Set()); }} aria-current={hl ? 'true' : undefined}
          className="flex min-w-0 flex-1 items-center gap-2.5 text-left">
          <span className="min-w-0 flex-1">
            <span className={cx('block truncate text-[13px] font-medium', hl ? 'text-white' : 'text-slate-900 dark:text-white')}>{b.firm}</span>
            <span className={cx('block truncate text-[11px]', hl ? 'text-white/75' : 'text-slate-500')}>{b.db}{b.inn ? ` · ${b.inn}` : ''}</span>
          </span>
          {on && <CheckCircle2 className={cx('h-4 w-4 shrink-0', hl ? 'text-white' : 'text-brand-500')} aria-label="Ulangan" />}
        </button>
      </div>
    );
  };
  const groupTitle = (text: string, n: number) => (
    <div className="flex items-center justify-between px-2.5 pb-1 pt-3 text-[11px] font-semibold uppercase tracking-wider text-slate-400 first:pt-1">
      <span>{text}</span><span className="font-normal normal-case tracking-normal">{n}</span>
    </div>
  );

  return (
    <Card className="grid overflow-hidden md:grid-cols-[280px_1fr]">
      {/* Chap: qaysi bazani ulash */}
      <div className="flex min-h-0 flex-col border-b border-slate-200 bg-slate-50/60 p-3 dark:border-slate-800 dark:bg-slate-900/40 md:border-b-0 md:border-r">
        <div className="mb-2 px-1 text-sm font-semibold text-slate-900 dark:text-white">Qaysi bazani ulamoqchisiz?</div>
        <div className="relative">
          <Search className="pointer-events-none absolute left-2.5 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
          <input value={q} onChange={(e) => setQ(e.target.value)} placeholder="Firma, baza, STIR…"
            onKeyDown={(e) => { if (e.key === 'Escape') setQ(''); }}
            className={cx(inputCls, 'pl-8')} />
        </div>
        <div className="mt-2 flex items-center gap-1 px-0.5 text-xs">
          <button className="rounded px-1.5 py-1 font-medium text-brand-700 hover:bg-brand-50 dark:text-brand-300 dark:hover:bg-slate-800"
            onClick={() => toggle([...list.added, ...list.rest].map((b) => b.id), true)}>Hammasini belgilash</button>
          {checked.size > 0 && <button className="rounded px-1.5 py-1 text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800" onClick={() => setChecked(new Set())}>Tozalash ({checked.size})</button>}
        </div>
        <div className="-mx-1 mt-1 max-h-[calc(100vh-280px)] min-h-[240px] overflow-y-auto px-1">
          {list.added.length > 0 && <>{groupTitle('Ulangan', list.added.length)}{list.added.map((b) => row(b, true))}</>}
          {list.rest.length > 0 && <>{groupTitle(list.added.length > 0 ? 'Boshqa bazalar' : 'Bazalar', list.rest.length)}{list.rest.map((b) => row(b, false))}</>}
          {list.added.length + list.rest.length === 0 && <p className="px-2 py-6 text-center text-sm text-slate-500">Mos baza topilmadi.</p>}
        </div>
      </div>

      {/* O'ng: tanlangan bazaning ulanishi */}
      <div className="min-w-0 p-5">
        {checked.size > 0 ? (
          <CommonLogin bases={bases} ids={[...checked]} onClear={() => setChecked(new Set())}
            onApplied={(applied) => { save([...new Set([...applied, ...ids])]); setChecked(new Set()); }} />
        ) : current ? (
          <BaseConnection key={current.id} base={current} mac={mac} added={ids.includes(current.id)}
            onSaved={() => { if (!ids.includes(current.id)) save([current.id, ...ids]); }}
            onRemove={() => save(ids.filter((x) => x !== current.id))} />
        ) : (
          <div className="grid h-full min-h-48 place-items-center text-center text-sm text-slate-500">
            <div>
              <PlugZap className="mx-auto mb-2 h-6 w-6 text-slate-300" />
              Chapdagi ro'yxatdan bazani tanlang — uning 1C ulanishi shu yerda sozlanadi.
            </div>
          </div>
        )}
      </div>
    </Card>
  );
}

/** Belgilangan bir nechta baza uchun bir xil login va parol (rejim — COM): chapda belgilanganlar, o'ngda shu forma. */
function CommonLogin({ bases, ids, onApplied, onClear }: { bases: BaseInfo[]; ids: number[]; onApplied: (ids: number[]) => void; onClear: () => void }) {
  const [user, setUser] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState<Status>(null);
  const names = ids.map((id) => bases.find((b) => b.id === id)).filter((b): b is BaseInfo => !!b);

  const apply = async () => {
    setBusy(true); setMsg(null);
    try {
      const r = await bridge.call<{ count: number }>('onec.applyCommon', { ids, user: user.trim(), password });
      setPassword('');
      onApplied(ids);
      setMsg({ tone: 'ok', text: `${r.count} ta bazaga login qo'llandi (rejim: COM). Endi ular «Ulangan» da, Vedomost va Tovar astatkada ko'rinadi.` });
    } catch (e) {
      setMsg({ tone: 'error', text: e instanceof Error ? e.message : String(e) });
    } finally { setBusy(false); }
  };

  return (
    <div className="mx-auto max-w-2xl">
      <div className="mb-5 flex items-start gap-3">
        <div className="grid h-11 w-11 shrink-0 place-items-center rounded-xl bg-brand-600 text-white"><ShieldCheck className="h-5 w-5" /></div>
        <div className="min-w-0 flex-1">
          <h3 className="text-lg font-semibold leading-tight text-slate-900 dark:text-white">Umumiy login</h3>
          <p className="mt-0.5 text-sm text-slate-500">{names.length} ta bazaga bir xil foydalanuvchi va parol qo'yiladi, ulanish rejimi «COM» bo'ladi.</p>
        </div>
        <button onClick={onClear} title="Belgilarni olib tashlash" className="rounded-lg p-1.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700 dark:hover:bg-slate-800"><X className="h-4 w-4" /></button>
      </div>

      <div className="mb-5 rounded-xl border border-slate-200 bg-slate-50/70 p-3 dark:border-slate-800 dark:bg-slate-900/40">
        <div className="mb-2 text-[11px] font-semibold uppercase tracking-wider text-slate-400">Belgilangan bazalar · {names.length}</div>
        <div className="flex max-h-36 flex-wrap gap-1.5 overflow-y-auto pr-1">
          {names.map((b) => <Chip key={b.id}>{b.firm}</Chip>)}
        </div>
      </div>

      <div className="grid gap-4 sm:grid-cols-2">
        <Field label="1C foydalanuvchi"><input value={user} onChange={(e) => setUser(e.target.value)} autoComplete="off" placeholder="masalan, Абдуллаев Ш." className={inputCls} /></Field>
        <Field label="Parol"><input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" className={inputCls} /></Field>
      </div>

      <div className="mt-6 flex flex-wrap items-center gap-3 border-t border-slate-200 pt-5 dark:border-slate-800">
        <Button variant="primary" icon={busy ? Loader2 : Save} className={cx(busy && '[&>svg]:animate-spin')}
          disabled={busy || ids.length === 0 || !user.trim() || !password} onClick={() => void apply()}>
          {`Hammasiga qo'llash (${ids.length})`}
        </Button>
        <span className="text-xs text-slate-500">Parol shu kompyuterda shifrlanib saqlanadi.</span>
      </div>
      {msg && (
        <div className={cx('mt-4 rounded-lg px-3.5 py-2.5 text-sm', msg.tone === 'ok'
          ? 'bg-emerald-50 text-emerald-800 dark:bg-emerald-500/10 dark:text-emerald-300' : 'bg-red-50 text-red-800 dark:bg-red-500/10 dark:text-red-300')}>{msg.text}</div>
      )}
    </div>
  );
}

type Status = { tone: 'ok' | 'error' | 'info'; text: string } | null;

function BaseConnection({ base, mac, added, onSaved, onRemove }: { base: BaseInfo; mac: boolean; added: boolean; onSaved: () => void; onRemove: () => void }) {
  const [info, setInfo] = useState<OneCInfo | null>(null);
  const [user, setUser] = useState('');
  const [password, setPassword] = useState('');
  const [remember, setRemember] = useState(true);
  const [mode, setMode] = useState<OneCMode>('auto');
  const [comServer, setComServer] = useState('');
  const [comBase, setComBase] = useState('');
  const [comStatus, setComStatus] = useState('');
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState<Status>(null);
  const [more, setMore] = useState(false);

  const load = useCallback(async () => {
    try {
      const i = await bridge.call<OneCInfo>('onec.get', { id: base.id });
      setInfo(i);
      return i;
    } catch (e) {
      setStatus({ tone: 'error', text: e instanceof Error ? e.message : String(e) });
      return null;
    }
  }, [base.id]);

  useEffect(() => {
    void load().then((i) => {
      if (!i) return;
      setUser(i.user); setRemember(i.remembered || !i.user); setMode(i.mode);
      setComServer(i.comServer); setComBase(i.comBase); setComStatus(i.comStatus);
    });
  }, [load]);

  const ready = info?.mode === 'web' || (!!info?.user && !!info?.hasPassword);
  const web = mode === 'web';
  const showCom = !mac && (mode === 'auto' || mode === 'com');
  const needsRegistration = /ro'yxatdan o'tmagan/i.test(comStatus);

  const save = async (andTest: boolean) => {
    setBusy(true);
    setStatus(null);
    try {
      await bridge.call('onec.save', { id: base.id, user, password: password || undefined, remember, mode, comServer, comBase });
      setPassword('');
      await load();
      onSaved();
      if (andTest) {
        const t = await bridge.call<OneCTest>('onec.test', { id: base.id });
        setStatus({ tone: t.ok ? 'ok' : 'error', text: t.message });
      } else setStatus({ tone: 'info', text: 'Saqlandi.' });
    } catch (e) {
      setStatus({ tone: 'error', text: e instanceof Error ? e.message : String(e) });
    } finally {
      setBusy(false);
    }
  };

  const registerCom = async () => {
    setBusy(true);
    setStatus(null);
    try {
      const r = await bridge.call<OneCTest>('onec.registerCom');
      setComStatus(r.message);
      setStatus({ tone: r.ok ? 'ok' : 'error', text: r.message });
    } catch (e) { setStatus({ tone: 'error', text: e instanceof Error ? e.message : String(e) }); } finally { setBusy(false); }
  };

  return (
    <div>
      {/* Sarlavha */}
      <div className="flex items-start gap-3">
        <div className="grid h-10 w-10 shrink-0 place-items-center rounded-xl bg-brand-600 text-xs font-bold text-white">1C</div>
        <div className="min-w-0 flex-1">
          <div className="truncate font-semibold text-slate-900 dark:text-white">{base.firm}</div>
          <div className="truncate text-xs text-slate-500">{base.db}{base.server ? ` · ${base.server}` : ''}</div>
          {info && (
            <div className="mt-1.5 flex flex-wrap gap-1.5">
              {!mac && <Chip>{modeShort[info.mode]}</Chip>}
              {info.mode !== 'web' && (ready ? <Chip tone="ok">Login saqlangan</Chip> : <Chip tone="warn">Login kiritilmagan</Chip>)}
            </div>
          )}
        </div>
        {added && (
          <button onClick={onRemove} title="Ulanganlar ro'yxatidan olib tashlash (baza va uning sozlamalari o'chmaydi)"
            className="rounded-lg p-1.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700 dark:hover:bg-slate-800">
            <X className="h-4 w-4" />
          </button>
        )}
      </div>

      {!info ? (
        <div className="grid h-40 place-items-center"><Loader2 className="h-5 w-5 animate-spin text-brand-500" /></div>
      ) : (
        <form className="mt-5 space-y-4" onSubmit={(e) => { e.preventDefault(); void save(true); }}>
          {/* 1. Ulanish usuli */}
          {!mac && (
            <div>
              <div className="mb-1.5 text-xs font-medium text-slate-500">Ulanish usuli</div>
              <div className="inline-flex rounded-lg border border-slate-200 p-0.5 text-sm dark:border-slate-700" role="radiogroup" aria-label="Ulanish usuli">
                {modes.map(([m, label]) => (
                  <button key={m} type="button" role="radio" aria-checked={mode === m} onClick={() => setMode(m)}
                    className={cx('rounded-md px-3 py-1.5 font-medium', mode === m ? 'bg-brand-600 text-white' : 'text-slate-600 hover:bg-slate-100 dark:text-slate-300 dark:hover:bg-slate-800')}>
                    {label}
                  </button>
                ))}
              </div>
              <p className="mt-1.5 text-xs text-slate-500">{modes.find(([m]) => m === mode)?.[2]}</p>
            </div>
          )}

          {/* 2. Server (COM uchun) */}
          {showCom && (
            <div className="grid gap-3 sm:grid-cols-2">
              <Field label="1C server (klaster)"><input value={comServer} onChange={(e) => setComServer(e.target.value)} className={inputCls} placeholder="tas-1cbuxapp-01" /></Field>
              <Field label="Serverdagi baza nomi"><input value={comBase} onChange={(e) => setComBase(e.target.value)} className={inputCls} placeholder="baza01" /></Field>
            </div>
          )}

          {/* 3. Login */}
          {web ? (
            <p className="rounded-lg bg-slate-50 px-3 py-2.5 text-sm text-slate-600 dark:bg-slate-800/60 dark:text-slate-300">
              Login kerak emas: «Tekshirish» bosilganda shu bazaning 1C tabi ochiladi — kirilmagan bo'lsa, o'zingiz kirasiz.
            </p>
          ) : (
            <div className="grid gap-3 sm:grid-cols-2">
              <Field label="1C foydalanuvchi">
                <input value={user} onChange={(e) => setUser(e.target.value)} autoComplete="off" className={inputCls} placeholder="Абдуллаев Ш." />
              </Field>
              <Field label={<>Parol {info.hasPassword && <span className="text-emerald-600">· saqlangan</span>}</>}>
                <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password"
                  className={inputCls} placeholder={info.hasPassword ? '•••••• (o\'zgartirish uchun yozing)' : ''} />
              </Field>
            </div>
          )}

          {/* Amallar */}
          <div className="flex flex-wrap items-center gap-3 border-t border-slate-100 pt-4 dark:border-slate-800">
            {!web && (
              <label className="flex items-center gap-2 text-sm text-slate-600 dark:text-slate-300" title="Windows foydalanuvchisiga shifrlangan holda saqlanadi">
                <input type="checkbox" checked={remember} onChange={(e) => setRemember(e.target.checked)} className="h-4 w-4 accent-brand-600" />
                Parolni eslab qolish
              </label>
            )}
            <div className="ml-auto flex gap-2">
              <Button icon={Save} onClick={() => void save(false)} disabled={busy || (!web && !user.trim())}>Saqlash</Button>
              <Button type="submit" variant="primary" icon={busy ? Loader2 : PlugZap} className={busy ? '[&>svg]:animate-spin' : ''}
                disabled={busy || (!web && (!user.trim() || (!password && !info.hasPassword)))}>
                Saqlash va tekshirish
              </Button>
            </div>
          </div>

          {status && (
            <p className={cx('rounded-lg px-3 py-2 text-sm',
              status.tone === 'ok' ? 'bg-emerald-50 text-emerald-800 dark:bg-emerald-500/10 dark:text-emerald-300'
                : status.tone === 'error' ? 'bg-red-50 text-red-800 dark:bg-red-500/10 dark:text-red-300'
                  : 'bg-slate-50 text-slate-600 dark:bg-slate-800/60 dark:text-slate-300')}>
              {status.text}
            </p>
          )}

          {/* Qo'shimcha: texnik tafsilotlar yig'ilgan */}
          <div>
            <button type="button" onClick={() => setMore((v) => !v)} className="flex items-center gap-1 text-xs font-medium text-slate-500 hover:text-slate-700 dark:hover:text-slate-300">
              <ChevronDown className={cx('h-3.5 w-3.5 transition-transform', !more && '-rotate-90')} /> Qo'shimcha: COM holati va OData manzili
            </button>
            {more && (
              <div className="mt-2 space-y-2 rounded-lg bg-slate-50 p-3 text-xs text-slate-600 dark:bg-slate-800/60 dark:text-slate-300">
                {!mac && <p className="flex items-start gap-1.5"><Cpu className="mt-0.5 h-3.5 w-3.5 shrink-0 text-slate-400" />{comStatus}</p>}
                <p>OData: <span className="break-all">{info.oDataUrl}</span></p>
                <p className="text-slate-500">
                  COM uchun kompyuterda 1C platformasi kerak (comcntr.dll ro'yxatdan o'tkazilmasa ham ishlaydi). OData uchun bazada «Standart OData
                  interfeysi» nashr qilingan bo'lishi kerak — bank importi va AI ning umumiy 1C so'rovi doim OData orqali.
                </p>
                {!mac && needsRegistration && (
                  <Button icon={ShieldCheck} disabled={busy} onClick={() => void registerCom()}
                    title="Odatda kerak emas. comcntr.dll ni regsvr32 bilan ro'yxatdan o'tkazadi (administrator ruxsati so'raladi)">
                    COM ni ro'yxatdan o'tkazish
                  </Button>
                )}
              </div>
            )}
          </div>
        </form>
      )}
    </div>
  );
}
