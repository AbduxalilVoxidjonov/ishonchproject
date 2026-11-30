import { useCallback, useEffect, useState } from 'react';
import { AlarmClock, AlertTriangle, CheckCircle2, Circle, Landmark, Loader2, Plus, RefreshCw, Scale, Trash2, TrendingDown, TrendingUp, Wallet, Receipt, type LucideIcon } from 'lucide-react';
import { bridge } from '../lib/bridge';
import { formatDate, formatMoney, isoDate } from '../lib/format';
import type { BaseInfo, CheckReport, CurrencyRate, Integrations, Reminder, RemindersState } from '../lib/types';
import { CheckView } from '../components/CheckView';
import { Button, Card, PageHeader, cx } from '../components/ui';

const inputCls =
  'h-9 rounded-lg border border-slate-200 bg-white px-2.5 text-sm text-slate-900 outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 ' +
  'dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:[color-scheme:dark] dark:focus:ring-brand-500/20';

function Kpi({ title, value, icon: Icon, tone }: { title: string; value: number | undefined; icon: LucideIcon; tone?: string }) {
  return (
    <Card className="p-4">
      <div className="flex items-center gap-2 text-xs font-medium text-slate-500"><Icon className={cx('h-4 w-4', tone)} /> {title}</div>
      <div className={cx('mt-1.5 text-lg font-semibold tabular-nums', (value ?? 0) < 0 ? 'text-red-600 dark:text-red-400' : 'text-slate-900 dark:text-white')}>
        {value === undefined ? '—' : formatMoney(value)}
      </div>
    </Card>
  );
}

const repeatText: Record<Reminder['repeat'], string> = { monthly: 'Har oy', quarterly: 'Har chorak (yan, apr, iyul, okt)', yearly: 'Har yili', once: 'Bir marta' };

/** «Bugun» — tanlangan baza bo'yicha asosiy ko'rsatkichlar va tekshiruv, Markaziy bank kurslari, yaqinlashayotgan muddatlar. */
const months = ['yanvar', 'fevral', 'mart', 'aprel', 'may', 'iyun', 'iyul', 'avgust', 'sentabr', 'oktabr', 'noyabr', 'dekabr'];
const weekdays = ['yakshanba', 'dushanba', 'seshanba', 'chorshanba', 'payshanba', 'juma', 'shanba'];

function greeting(d: Date) {
  const h = d.getHours();
  return h < 5 ? 'Xayrli tun' : h < 11 ? 'Xayrli tong' : h < 17 ? 'Xayrli kun' : 'Xayrli kech';
}

/** «Boshlash uchun qadamlar»: baza tanlash, AI kaliti, Telegram — bajarilganlari belgilanadi. */
function Steps({ selected, info, onPickBase, onOpenSettings }: {
  selected: BaseInfo | null; info: Integrations | null; onPickBase: () => void; onOpenSettings: () => void;
}) {
  const steps = [
    { done: !!selected, title: selected ? `Baza tanlandi — ${selected.firm}` : 'Bazani tanlang', action: onPickBase, label: 'Tanlash' },
    { done: !!info?.aiConfigured, title: 'AI yordamchini ulang', action: onOpenSettings, label: 'Ulash' },
    { done: !!info?.telegramConfigured, title: 'Telegram eslatmalarini ulang', action: onOpenSettings, label: 'Ulash' },
  ];
  if (steps.every((s) => s.done)) return null;
  return (
    <Card className="p-4">
      <h2 className="text-sm font-semibold text-slate-900 dark:text-white">Boshlash uchun {steps.length} qadam</h2>
      <div className="mt-2 divide-y divide-slate-100 dark:divide-slate-800">
        {steps.map((s, i) => (
          <div key={i} className="flex items-center gap-3 py-2 text-sm">
            {s.done ? <CheckCircle2 className="h-5 w-5 shrink-0 text-brand-600" /> : <Circle className="h-5 w-5 shrink-0 text-slate-300" />}
            <span className={cx('min-w-0 flex-1 truncate', s.done ? 'text-slate-500 line-through decoration-slate-300' : 'text-slate-800 dark:text-slate-100')}>{s.title}</span>
            {!s.done && <Button variant="primary" className="h-8" onClick={s.action}>{s.label}</Button>}
          </div>
        ))}
      </div>
    </Card>
  );
}

export function TodayPage({ selected, onPickBase, onOpenSettings, onNotify }: {
  selected: BaseInfo | null;
  onPickBase: () => void;
  onOpenSettings: () => void;
  onNotify: (text: string, tone: 'success' | 'error') => void;
}) {
  const [date, setDate] = useState(() => isoDate(new Date()));
  const [report, setReport] = useState<CheckReport | null>(null);
  const [running, setRunning] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [rates, setRates] = useState<CurrencyRate[] | null>(null);
  const [ratesError, setRatesError] = useState<string | null>(null);
  const [rem, setRem] = useState<RemindersState | null>(null);
  const [adding, setAdding] = useState(false);
  const [info, setInfo] = useState<Integrations | null>(null);
  const now = new Date();

  useEffect(() => {
    bridge.call<CurrencyRate[]>('rates.get').then(setRates).catch((e) => setRatesError(e instanceof Error ? e.message : String(e)));
    bridge.call<RemindersState>('reminders.list').then(setRem).catch(() => undefined);
    bridge.call<Integrations>('settings.get').then(setInfo).catch(() => undefined);
  }, []);
  useEffect(() => { setReport(null); setError(null); }, [selected?.id]);

  const run = useCallback(async () => {
    if (!selected) return;
    setRunning(true);
    setError(null);
    try { setReport(await bridge.call<CheckReport>('checks.run', { id: selected.id, date })); }
    catch (e) { setReport(null); setError(e instanceof Error ? e.message : String(e)); }
    finally { setRunning(false); }
  }, [selected, date]);

  const k = report?.kpis ?? undefined;
  const shown = rates?.filter((r) => ['USD', 'EUR', 'RUB', 'CNY', 'KZT'].includes(r.code)) ?? [];

  return (
    <div className="mx-auto flex h-full max-w-6xl flex-col">
      <PageHeader
        title={greeting(now)}
        subtitle={`${now.getDate()}-${months[now.getMonth()]}, ${weekdays[now.getDay()]}` + (selected ? ` · ${selected.firm} · ${selected.db}` : ' · bazani tanlang — ko\'rsatkichlar va tekshiruv shu baza bo\'yicha')}
      >
        {selected ? (
          <div className="flex items-end gap-2">
            <input type="date" value={date} onChange={(e) => setDate(e.target.value)} className={inputCls} aria-label="Sana holatiga" />
            <Button variant="primary" icon={running ? Loader2 : RefreshCw} disabled={running || !date} className={running ? '[&>svg]:animate-spin' : ''} onClick={() => void run()}>
              {running ? 'Tekshirilmoqda…' : 'Tekshirish'}
            </Button>
          </div>
        ) : <Button variant="primary" onClick={onPickBase}>Bazani tanlash</Button>}
      </PageHeader>

      <div className="grid min-h-0 flex-1 gap-4 lg:grid-cols-[1fr_300px]">
        <div className="flex min-h-0 flex-col gap-4">
          <Steps selected={selected} info={info} onPickBase={onPickBase} onOpenSettings={onOpenSettings} />
          {selected && (
            <div className="grid grid-cols-2 gap-3 xl:grid-cols-5">
              <Kpi title="Kassa" value={k?.cash} icon={Wallet} tone="text-emerald-500" />
              <Kpi title="Bank" value={k?.bank} icon={Landmark} tone="text-sky-500" />
              <Kpi title="Debitorlik" value={k?.receivables} icon={TrendingUp} tone="text-brand-500" />
              <Kpi title="Kreditorlik" value={k?.payables} icon={TrendingDown} tone="text-amber-500" />
              <Kpi title="Soliq (to'lanmagan)" value={k?.tax} icon={Receipt} tone="text-red-500" />
            </div>
          )}
          {error && (
            <div className="flex items-start gap-3 rounded-xl border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800 dark:border-red-500/30 dark:bg-red-950/50 dark:text-red-200">
              <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" /> <span>{error}</span>
            </div>
          )}
          {report && <CheckView report={report} />}
          {selected && !report && !running && !error && (
            <Card className="grid flex-1 place-items-center p-8 text-center text-sm text-slate-500">
              <div>
                <Scale className="mx-auto mb-2 h-6 w-6 text-slate-400" />
                «Tekshirish» — ko'rsatkichlar va raqamlar tekshiruvi (ОСВ balansi, manfiy kassa/bank, ombor, qarzlar, soliqlar, kontragentlar, yangi provodkalar).
              </div>
            </Card>
          )}
        </div>

        <div className="flex flex-col gap-4">
          <Card className="p-4">
            <h2 className="text-sm font-semibold text-slate-900 dark:text-white">Markaziy bank kurslari</h2>
            {ratesError && <p className="mt-2 text-xs text-slate-500">{ratesError}</p>}
            {!rates && !ratesError && <Loader2 className="mt-2 h-4 w-4 animate-spin text-slate-400" />}
            <div className="mt-2 divide-y divide-slate-100 dark:divide-slate-800">
              {shown.map((r) => (
                <div key={r.code} className="flex items-center justify-between py-1.5 text-sm">
                  <span className="font-medium text-slate-700 dark:text-slate-200">{r.code}</span>
                  <span className="tabular-nums text-slate-900 dark:text-white">{formatMoney(r.rate)}</span>
                  <span className={cx('w-16 text-right text-xs tabular-nums', r.diff < 0 ? 'text-red-600' : r.diff > 0 ? 'text-emerald-600' : 'text-slate-400')}>
                    {r.diff > 0 ? '+' : ''}{r.diff.toFixed(2)}
                  </span>
                </div>
              ))}
            </div>
            {shown[0] && <p className="mt-1 text-xs text-slate-400">{shown[0].date} · cbu.uz</p>}
          </Card>

          <Card className="p-4">
            <div className="flex items-center justify-between">
              <h2 className="flex items-center gap-1.5 text-sm font-semibold text-slate-900 dark:text-white"><AlarmClock className="h-4 w-4 text-amber-500" /> Muddatlar</h2>
              <Button variant="ghost" icon={Plus} onClick={() => setAdding((v) => !v)}>Qo'shish</Button>
            </div>
            {adding && <ReminderForm onSaved={(s) => { setRem(s); setAdding(false); onNotify('Eslatma saqlandi', 'success'); }} onError={(m) => onNotify(m, 'error')} />}
            {rem && rem.all.length === 0 && !adding && (
              <p className="mt-2 text-xs text-slate-500">Soliq hisobotlari, to'lovlar, ish haqi kunlarini kiriting — muddatdan oldin Telegramga eslatiladi.</p>
            )}
            <div className="mt-2 space-y-1.5">
              {rem?.upcoming.map((u) => (
                <div key={u.id + u.due} className="flex items-start gap-2 text-sm">
                  <span className={cx('mt-0.5 w-14 shrink-0 rounded px-1.5 py-0.5 text-center text-xs font-medium tabular-nums',
                    u.daysLeft <= 1 ? 'bg-red-100 text-red-700 dark:bg-red-500/15 dark:text-red-300' : u.daysLeft <= 5 ? 'bg-amber-100 text-amber-800 dark:bg-amber-500/15 dark:text-amber-300' : 'bg-slate-100 text-slate-600 dark:bg-slate-800 dark:text-slate-300')}>
                    {u.daysLeft === 0 ? 'bugun' : `${u.daysLeft} kun`}
                  </span>
                  <div className="min-w-0 flex-1">
                    <div className="text-slate-800 dark:text-slate-100">{u.title}</div>
                    <div className="text-xs text-slate-500">{formatDate(u.due)}{u.note ? ' · ' + u.note : ''}</div>
                  </div>
                  <button title="O'chirish" className="rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-red-600 dark:hover:bg-slate-800"
                    onClick={() => void bridge.call<RemindersState>('reminders.remove', { id: u.id }).then(setRem)}>
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              ))}
            </div>
            {rem && rem.all.length > rem.upcoming.length && <p className="mt-2 text-xs text-slate-400">Yana {rem.all.length - rem.upcoming.length} ta eslatmaning muddati 45 kundan keyin.</p>}
          </Card>
        </div>
      </div>
    </div>
  );
}

function ReminderForm({ onSaved, onError }: { onSaved: (s: RemindersState) => void; onError: (m: string) => void }) {
  const [r, setR] = useState<Reminder>({ id: '', title: '', repeat: 'monthly', day: 15, month: 1, date: null, shiftWeekend: true, notifyDaysBefore: 3, note: '' });
  const set = (p: Partial<Reminder>) => setR((x) => ({ ...x, ...p }));
  const save = async () => {
    try { onSaved(await bridge.call<RemindersState>('reminders.save', { reminder: r })); }
    catch (e) { onError(e instanceof Error ? e.message : String(e)); }
  };
  return (
    <div className="mt-3 space-y-2 rounded-lg border border-slate-200 p-3 text-sm dark:border-slate-700">
      <input value={r.title} onChange={(e) => set({ title: e.target.value })} placeholder="Nomi (masalan: QQS hisoboti)" maxLength={200} className={cx(inputCls, 'w-full')} />
      <select value={r.repeat} onChange={(e) => set({ repeat: e.target.value as Reminder['repeat'] })} className={cx(inputCls, 'w-full')}>
        {Object.entries(repeatText).map(([v, t]) => <option key={v} value={v}>{t}</option>)}
      </select>
      {r.repeat === 'once' ? (
        <input type="date" value={r.date ?? ''} onChange={(e) => set({ date: e.target.value })} className={cx(inputCls, 'w-full')} />
      ) : (
        <div className="flex gap-2">
          <label className="flex-1 text-xs text-slate-500">Kun
            <input type="number" min={1} max={31} value={r.day} onChange={(e) => set({ day: Number(e.target.value) })} className={cx(inputCls, 'mt-1 w-full')} />
          </label>
          {r.repeat === 'yearly' && (
            <label className="flex-1 text-xs text-slate-500">Oy
              <input type="number" min={1} max={12} value={r.month} onChange={(e) => set({ month: Number(e.target.value) })} className={cx(inputCls, 'mt-1 w-full')} />
            </label>
          )}
        </div>
      )}
      <label className="block text-xs text-slate-500">Necha kun oldin eslatish
        <input type="number" min={0} max={30} value={r.notifyDaysBefore} onChange={(e) => set({ notifyDaysBefore: Number(e.target.value) })} className={cx(inputCls, 'mt-1 w-full')} />
      </label>
      <label className="flex items-center gap-2 text-xs text-slate-600 dark:text-slate-300">
        <input type="checkbox" checked={r.shiftWeekend} onChange={(e) => set({ shiftWeekend: e.target.checked })} className="h-4 w-4 accent-brand-600" />
        Dam olish kuniga to'g'ri kelsa — dushanbaga
      </label>
      <input value={r.note} onChange={(e) => set({ note: e.target.value })} placeholder="Izoh (ixtiyoriy)" maxLength={500} className={cx(inputCls, 'w-full')} />
      <Button variant="primary" className="w-full" disabled={!r.title.trim()} onClick={() => void save()}>Saqlash</Button>
    </div>
  );
}
