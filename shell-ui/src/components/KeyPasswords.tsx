import { useCallback, useEffect, useState } from 'react';
import { CheckCircle2, KeyRound, Loader2, RefreshCw, Trash2 } from 'lucide-react';
import { bridge } from '../lib/bridge';
import type { KeyPasswords as KeyPasswordsData, KeyPasswordInfo } from '../lib/types';
import { Button, Card, cx } from './ui';

/*
 * Sozlamalar → «Kalitlar paroli»: ERI (E-IMZO) kalitlar ro'yxati; har bir kalit paroli shu yerda bir marta kiritiladi,
 * shu kompyuterda shifrlab saqlanadi va hech bir bo'limda qayta so'ralmaydi (E-IMZO oynasiga o'zi kiritiladi).
 */

const inputCls =
  'h-9 w-44 min-w-0 shrink rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:focus:ring-brand-500/20';

function KeyRow({ k, onChanged }: { k: KeyPasswordInfo; onChanged: () => void }) {
  const [pw, setPw] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const run = async (fn: () => Promise<unknown>) => {
    setBusy(true); setErr('');
    try { await fn(); setPw(''); onChanged(); } catch (e) { setErr(e instanceof Error ? e.message : String(e)); } finally { setBusy(false); }
  };
  const save = () => { if (pw) void run(() => bridge.call('keys.save', { serial: k.serial, password: pw })); };
  return (
    <div className={cx('min-w-0 border-b border-slate-100 px-4 py-3 dark:border-slate-800', !k.active && 'opacity-60')}>
      <div className="flex items-start gap-2">
        <KeyRound className={cx('mt-0.5 h-4 w-4 shrink-0', k.hasPassword ? 'text-brand-500' : 'text-slate-400')} aria-hidden />
        <div className="min-w-0 flex-1">
          <div className="truncate text-sm font-medium text-slate-900 dark:text-white" title={k.title}>{k.title}</div>
          <div className="truncate text-xs text-slate-500" title={k.file}>
            {k.expired ? <span className="text-red-600 dark:text-red-400">Muddati tugagan · </span> : null}
            {k.hasPassword
              ? <span className="inline-flex items-center gap-1 text-brand-700 dark:text-brand-300"><CheckCircle2 className="h-3.5 w-3.5" /> Parol saqlangan</span>
              : 'Parol saqlanmagan'}
            {k.file ? ` · ${k.file}` : ''}
          </div>
        </div>
      </div>
      <label className="mt-2 flex cursor-pointer items-center gap-2 pl-6 text-xs text-slate-600 dark:text-slate-300"
        title="Belgilanmasa — bu kalit dasturning boshqa joylarida (hisobotlar, kalit tanlash) ko'rinmaydi">
        <input type="checkbox" className="h-4 w-4 accent-brand-600" checked={k.active}
          onChange={(e) => void run(() => bridge.call('keys.active', { serial: k.serial, active: e.target.checked }))} />
        Doim ishlatiladi
      </label>
      <div className="mt-2 flex items-center gap-2 pl-6">
        <input type="password" autoComplete="new-password" value={pw} onChange={(e) => setPw(e.target.value)}
          onKeyDown={(e) => { if (e.key === 'Enter') save(); }}
          placeholder={k.hasPassword ? 'Yangi parol (almashtirish)' : 'Kalit paroli'} className={inputCls} />
        <Button variant="primary" onClick={save} disabled={busy || !pw}>Saqlash</Button>
        <span className="inline-flex h-9 w-9 shrink-0 items-center justify-center">{k.hasPassword && (
          <button onClick={() => void run(() => bridge.call('keys.remove', { serial: k.serial }))} disabled={busy} title="Saqlangan parolni o'chirish"
            className="rounded-lg p-2 text-slate-400 hover:bg-red-50 hover:text-red-600 dark:hover:bg-red-500/10">
            <Trash2 className="h-4 w-4" />
          </button>
        )}</span>
      </div>
      {err && <div className="mt-1 pl-6 text-xs text-red-600 dark:text-red-400">{err}</div>}
    </div>
  );
}

export function KeyPasswords() {
  const [data, setData] = useState<KeyPasswordsData | null>(null);
  const [loading, setLoading] = useState(true);
  const load = useCallback(async () => {
    setLoading(true);
    try { setData(await bridge.call<KeyPasswordsData>('keys.list')); }
    catch (e) { setData({ keys: [], error: e instanceof Error ? e.message : String(e) }); }
    finally { setLoading(false); }
  }, []);
  useEffect(() => { void load(); }, [load]);
  const saved = data?.keys.filter((k) => k.hasPassword).length ?? 0;
  return (
    <Card className="overflow-hidden">
      <div className="flex flex-wrap items-center gap-3 border-b border-slate-200 px-4 py-3 dark:border-slate-800">
        <div className="min-w-0 flex-1 basis-72">
          <h3 className="text-sm font-semibold text-slate-900 dark:text-white">Kalitlar paroli (ERI / E-IMZO)</h3>
          <p className="mt-0.5 text-xs text-slate-500">
            Parolni bir marta kiriting — u shu kompyuterda shifrlab saqlanadi va hech bir bo'limda (Soliq kabineti, Cheklar, Didox…) qayta so'ralmaydi:
            E-IMZO parol oynasiga o'zi kiritiladi.
          </p>
        </div>
        {data && <span className="text-xs text-slate-500">{saved} / {data.keys.length} ta saqlangan</span>}
        <Button onClick={() => void load()} disabled={loading}>
          {loading ? <Loader2 className="h-4 w-4 animate-spin" /> : <RefreshCw className="h-4 w-4" />} Kalitlarni o'qish
        </Button>
      </div>
      {loading && !data && <p className="px-4 py-8 text-center text-sm text-slate-500">Kalitlar o'qilmoqda…</p>}
      {data?.error && <p className="px-4 py-6 text-center text-sm text-amber-700 dark:text-amber-300">{data.error}</p>}
      {data && !data.error && data.keys.length === 0 && <p className="px-4 py-8 text-center text-sm text-slate-500">Kalitlar topilmadi — E-IMZO ishga tushganini tekshiring.</p>}
      <div className="grid grid-cols-1 md:grid-cols-2 2xl:grid-cols-3 [&>*]:border-r [&>*]:border-slate-100 dark:[&>*]:border-slate-800">
        {data?.keys.map((k) => <KeyRow key={k.serial} k={k} onChanged={() => void load()} />)}
      </div>
    </Card>
  );
}
