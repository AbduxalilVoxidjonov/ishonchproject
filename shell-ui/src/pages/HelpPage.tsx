import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  Bug, ChevronDown, Copy, Cpu, Database, Download, FolderOpen, Info, Keyboard, Loader2, Phone, PlugZap, Plus, RefreshCw, Search, Send, Settings2, Wrench, X,
} from 'lucide-react';
import { bridge } from '../lib/bridge';
import type { AppInfo, BaseInfo, HelpAction, OneCInfo, OneCMode, OneCTest, UpdateStatus } from '../lib/types';
import { Button, Card, PageHeader, cx } from '../components/ui';
import { IntegrationsCards } from '../components/IntegrationsCards';
import { ConnectionCard } from './ReportsPage';

const modeText: Record<OneCMode, string> = { auto: 'Avtomatik (COM → OData)', com: 'COM — kompyuterdagi 1C orqali', odata: 'OData — veb-server orqali', web: '1C oynasi orqali' };

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="mt-6 first:mt-0">
      <h2 className="mb-2 px-1 text-[11px] font-semibold uppercase tracking-wider text-slate-500">{title}</h2>
      {children}
    </section>
  );
}

function Chip({ tone = 'muted', children }: { tone?: 'ok' | 'warn' | 'muted'; children: ReactNode }) {
  return (
    <span className={cx('inline-flex items-center gap-1 rounded-full px-2.5 py-0.5 text-xs font-medium',
      tone === 'ok' ? 'bg-brand-50 text-brand-700 dark:bg-brand-500/15 dark:text-brand-300'
        : tone === 'warn' ? 'bg-amber-50 text-amber-800 dark:bg-amber-500/15 dark:text-amber-300'
          : 'bg-slate-100 text-slate-600 dark:bg-slate-800 dark:text-slate-300')}>
      {children}
    </span>
  );
}

/** Yig'iladigan blok (Sonardagi «Muammo bo'lsa…» kabi). */
function Collapsible({ icon: Icon, title, children }: { icon: typeof Wrench; title: string; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  return (
    <Card className="overflow-hidden">
      <button onClick={() => setOpen((o) => !o)} className="flex w-full items-center gap-2 px-5 py-3.5 text-left text-sm font-medium text-slate-800 hover:bg-slate-50 dark:text-slate-100 dark:hover:bg-slate-800/50">
        <Icon className="h-4 w-4 text-slate-400" /> {title}
        <ChevronDown className={cx('ml-auto h-4 w-4 text-slate-400 transition-transform', open && 'rotate-180')} />
      </button>
      {open && <div className="border-t border-slate-100 px-5 py-4 dark:border-slate-800">{children}</div>}
    </Card>
  );
}

/** «1C bazalari» dagi bitta baza: ulanish usuli, login holati, tekshirish, sozlash; × — ro'yxatdan olib tashlash (baza o'chmaydi). */
function OneCBaseCard({ base: selected, mac, onRemove }: { base: BaseInfo; mac: boolean; onRemove: () => void }) {
  const [info, setInfo] = useState<OneCInfo | null>(null);
  const [edit, setEdit] = useState(false);
  const [testing, setTesting] = useState(false);
  const [test, setTest] = useState<OneCTest | null>(null);

  const load = useCallback(async () => {
    if (!selected) return;
    try { setInfo(await bridge.call<OneCInfo>('onec.get', { id: selected.id })); } catch { setInfo(null); }
  }, [selected]);
  useEffect(() => { setInfo(null); setTest(null); setEdit(false); void load(); }, [load]);

  const ready = info?.mode === 'web' || (!!info?.user && !!info.hasPassword);
  const runTest = async () => {
    setTesting(true);
    setTest(null);
    try { setTest(await bridge.call<OneCTest>('onec.test', { id: selected.id })); }
    catch (e) { setTest({ ok: false, message: e instanceof Error ? e.message : String(e), objects: 0 }); }
    finally { setTesting(false); }
  };

  return (
    <>
      <Card className="p-5">
        <div className="flex flex-wrap items-center gap-4">
          <div className="grid h-11 w-11 shrink-0 place-items-center rounded-xl bg-brand-600 text-sm font-bold text-white">1C</div>
          <div className="min-w-0 flex-1">
            <div className="truncate font-semibold text-slate-900 dark:text-white">{selected.firm}</div>
            <div className="truncate text-xs text-slate-500">{selected.db}{selected.server ? ` · ${selected.server}` : ''}</div>
            <div className="mt-2 flex flex-wrap gap-1.5">
              {info && !mac && <Chip>{modeText[info.mode]}</Chip>}
              {info && info.mode !== 'web' && (ready ? <Chip tone="ok">Login saqlangan</Chip> : <Chip tone="warn">Login kiritilmagan</Chip>)}
              {test && <Chip tone={test.ok ? 'ok' : 'warn'}>{test.ok ? 'Ulangan' : 'Ulanmadi'}</Chip>}
            </div>
          </div>
          <div className="flex gap-2">
            <Button icon={testing ? Loader2 : PlugZap} className={testing ? '[&>svg]:animate-spin' : ''} disabled={testing || !ready} onClick={() => void runTest()}
              title={ready ? '' : 'Avval login va parolni kiriting («Sozlash»)'}>
              Tekshirish
            </Button>
            <Button variant={ready ? 'secondary' : 'primary'} icon={Settings2} onClick={() => setEdit((v) => !v)}>{edit ? 'Yopish' : 'Sozlash'}</Button>
            <button onClick={onRemove} title="Ro'yxatdan olib tashlash (baza va uning sozlamalari o'chmaydi)"
              className="rounded-lg p-2 text-slate-400 hover:bg-slate-100 hover:text-slate-700 dark:hover:bg-slate-800">
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>
        {test && <p className={cx('mt-3 text-sm', test.ok ? 'text-emerald-700 dark:text-emerald-400' : 'text-red-700 dark:text-red-400')}>{test.message}</p>}
      </Card>
      {edit && info && <div className="mt-3"><ConnectionCard base={selected} info={info} onSaved={load} mac={mac} /></div>}
      {info && !mac && (
        <div className="mt-2">
          <Collapsible icon={Wrench} title="Muammo bo'lsa — COM ulagichi holati va jurnal">
            <p className="flex items-start gap-2 text-sm text-slate-600 dark:text-slate-300"><Cpu className="mt-0.5 h-4 w-4 shrink-0 text-slate-400" />{info.comStatus}</p>
            <p className="mt-2 text-xs text-slate-500">
              COM uchun kompyuterda 1C:Предприятие platformasi (yupqa klient emas) o'rnatilgan bo'lishi kerak. OData uchun bazada «Standart OData interfeysi»
              nashr qilingan bo'lishi kerak. OData manzili: <span className="break-all">{info.oDataUrl}</span>
            </p>
          </Collapsible>
        </div>
      )}
    </>
  );
}

const listKey = 'ishonch.settingsBases';
const readList = (): number[] => {
  try { const v = JSON.parse(localStorage.getItem(listKey) ?? 'null'); return Array.isArray(v) ? v.filter((x) => typeof x === 'number') : []; } catch { return []; }
};
const writeList = (ids: number[]) => { try { localStorage.setItem(listKey, JSON.stringify(ids)); } catch { /* saqlanmasa ham ishlaydi */ } };

/** Bazani shu yerning o'zida qidirib tanlash (firma, baza nomi, STIR, server bo'yicha). */
function BasePicker({ bases, exclude, onPick }: { bases: BaseInfo[]; exclude: Set<number>; onPick: (b: BaseInfo) => void }) {
  const [open, setOpen] = useState(false);
  const [q, setQ] = useState('');
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false); };
    window.addEventListener('mousedown', close);
    return () => window.removeEventListener('mousedown', close);
  }, [open]);
  const list = useMemo(() => {
    const t = q.trim().toLocaleLowerCase('uz');
    return bases.filter((b) => !exclude.has(b.id) && (!t || [b.firm, b.db, b.inn, b.server].some((v) => v.toLocaleLowerCase('uz').includes(t)))).slice(0, 60);
  }, [bases, exclude, q]);
  const pick = (b: BaseInfo) => { onPick(b); setQ(''); setOpen(false); };
  return (
    <div ref={box} className="relative">
      {!open ? (
        <button onClick={() => setOpen(true)}
          className="flex w-full items-center justify-center gap-2 rounded-2xl border-2 border-dashed border-slate-200 px-5 py-4 text-sm font-medium text-slate-600 hover:border-brand-300 hover:bg-brand-50/40 hover:text-brand-700 dark:border-slate-700 dark:text-slate-300 dark:hover:bg-brand-500/10">
          <Plus className="h-4 w-4" /> Baza qo'shish
        </button>
      ) : (
        <Card className="p-3">
          <div className="relative">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
            <input autoFocus value={q} onChange={(e) => setQ(e.target.value)} placeholder="Firma, baza nomi (baza5), STIR yoki server"
              onKeyDown={(e) => { if (e.key === 'Escape') setOpen(false); if (e.key === 'Enter' && list[0]) pick(list[0]); }}
              className="h-10 w-full rounded-lg border border-slate-200 bg-white pl-9 pr-3 text-sm outline-none focus:border-brand-400 focus:ring-4 focus:ring-brand-100 dark:border-slate-700 dark:bg-slate-900 dark:text-white dark:focus:ring-brand-500/20" />
          </div>
          <div className="mt-2 max-h-72 overflow-y-auto">
            {list.length === 0 && <p className="px-3 py-4 text-center text-sm text-slate-500">Mos baza topilmadi.</p>}
            {list.map((b) => (
              <button key={b.id} onClick={() => pick(b)}
                className="flex w-full items-center gap-3 rounded-lg px-3 py-2 text-left hover:bg-slate-50 dark:hover:bg-slate-800">
                <Database className="h-4 w-4 shrink-0 text-slate-400" />
                <span className="min-w-0 flex-1">
                  <span className="block truncate text-sm font-medium text-slate-900 dark:text-white">{b.firm}</span>
                  <span className="block truncate text-xs text-slate-500">{b.db}{b.server ? ` · ${b.server}` : ''}{b.inn ? ` · STIR ${b.inn}` : ''}</span>
                </span>
              </button>
            ))}
          </div>
        </Card>
      )}
    </div>
  );
}

/**
 * «1C bazalari»: bir nechta bazani shu yerning o'zida qo'shib, har birining ulanishini sozlash. Ro'yxat shu kompyuterda eslab
 * qolinadi; birinchi ochilganda — hozir tanlangan baza.
 */
function OneCBasesSection({ bases, selected, mac }: { bases: BaseInfo[]; selected: BaseInfo | null; mac: boolean }) {
  const [ids, setIds] = useState<number[]>(() => {
    const saved = readList();
    return saved.length > 0 ? saved : selected ? [selected.id] : [];
  });
  const save = (next: number[]) => { setIds(next); writeList(next); };
  const shown = ids.map((id) => bases.find((b) => b.id === id)).filter((b): b is BaseInfo => !!b);
  return (
    <div className="space-y-3">
      {shown.length === 0 && (
        <Card className="flex items-center gap-4 p-5">
          <Database className="h-5 w-5 text-slate-400" />
          <p className="flex-1 text-sm text-slate-600 dark:text-slate-300">Hali baza qo'shilmagan — pastdagi «Baza qo'shish» dan tanlang. Bir nechta bazani qo'shish mumkin.</p>
        </Card>
      )}
      {shown.map((b) => <OneCBaseCard key={b.id} base={b} mac={mac} onRemove={() => save(ids.filter((x) => x !== b.id))} />)}
      <BasePicker bases={bases} exclude={new Set(ids)} onPick={(b) => save([...ids, b.id])} />
    </div>
  );
}

/** Yangilash paroli: bir marta kiritiladi, kompyuterda shifrlab saqlanadi; keyin yangilanishlar shu orqali olinadi. */
function UpdatePassword({ saved, busy, onSave }: { saved: boolean; busy: boolean; onSave: (token: string) => void }) {
  const [value, setValue] = useState('');
  const submit = () => {
    if (!value.trim()) return;
    onSave(value.trim());
    setValue('');
  };
  return (
    <div className="mt-4 border-t border-slate-200 pt-4 dark:border-slate-700">
      <label htmlFor="update-password" className="text-sm font-medium text-slate-700 dark:text-slate-200">Yangilash paroli</label>
      <div className="mt-1.5 flex gap-2">
        <input
          id="update-password"
          type="password"
          autoComplete="off"
          value={value}
          onChange={(e) => setValue(e.target.value)}
          onKeyDown={(e) => { if (e.key === 'Enter') submit(); }}
          placeholder={saved ? 'Saqlangan — almashtirish uchun yangisini kiriting' : 'Parolni kiriting'}
          className="min-w-0 flex-1 rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 outline-none focus:border-brand-500 dark:border-slate-600 dark:bg-slate-800 dark:text-white"
        />
        <Button variant="primary" onClick={submit} disabled={busy || !value.trim()}>Saqlash</Button>
      </div>
      <p className={`mt-1.5 text-xs ${saved ? 'text-emerald-600 dark:text-emerald-400' : 'text-slate-500'}`}>
        {saved
          ? '✓ Parol saqlangan — yangilanishlar shu orqali olinadi.'
          : 'Bir marta kiritiladi: shu kompyuterda shifrlab saqlanadi va yangilanishlar shu orqali olinadi.'}
      </p>
      {saved && (
        <button onClick={() => onSave('')} className="mt-1 text-xs text-slate-500 underline-offset-2 hover:text-red-600 hover:underline">
          Saqlangan parolni o'chirish
        </button>
      )}
    </div>
  );
}

export function HelpPage({ app, update, bases, selected, onHelp, onCheckUpdate, onInstallUpdate, onSaveUpdateToken }: {
  onSaveUpdateToken: (token: string) => void;
  app: AppInfo;
  update: UpdateStatus;
  bases: BaseInfo[];
  selected: BaseInfo | null;
  onHelp: (a: HelpAction) => void;
  onCheckUpdate: () => void;
  onInstallUpdate: () => void;
}) {
  return (
    <div className="mx-auto max-w-4xl pb-6">
      <PageHeader title={app.full === false ? 'Yangilanish' : 'Sozlamalar'} subtitle={`${app.name} · versiya ${app.version}`} />

      {app.full !== false && (
        <>
          <Section title="1C bazalari">
            <OneCBasesSection bases={bases} selected={selected} mac={app.platform === 'mac'} />
          </Section>

          <Section title="Ruxsatlar va ulanishlar">
            <div className="grid grid-cols-1 gap-4 md:grid-cols-2"><IntegrationsCards /></div>
          </Section>
        </>
      )}

      <Section title="Dastur">
        <div className="grid grid-cols-1 gap-4 md:grid-cols-2">
          <Card className="p-5">
            <h3 className="font-semibold text-slate-900 dark:text-white">Yangilanish</h3>
            <p className="mt-1 text-sm text-slate-500">
              {update.banner ?? (update.checking ? 'Tekshirilmoqda…' : 'Yangi versiyalar GitHub Release\'dan olinadi.')}
            </p>
            <div className="mt-4 flex flex-wrap gap-2">
              {update.banner
                ? <Button variant="primary" icon={Download} onClick={onInstallUpdate}>Yangilash</Button>
                : <Button variant="primary" icon={RefreshCw} onClick={onCheckUpdate} disabled={update.checking}>
                    {update.checking ? 'Tekshirilmoqda…' : 'Yangilanishni tekshirish'}
                  </Button>}
              <Button icon={Settings2} onClick={() => onHelp('updateSettings')}>Sozlamalar</Button>
            </div>
            <UpdatePassword saved={!!update.hasToken} busy={update.checking} onSave={onSaveUpdateToken} />
          </Card>

          <Card className="p-5">
            <h3 className="font-semibold text-slate-900 dark:text-white">Bog'lanish</h3>
            <p className="mt-1 text-sm text-slate-500">Savol yoki muammo bo'lsa yozing yoki qo'ng'iroq qiling.</p>
            <div className="mt-4 flex flex-col gap-2">
              <Button icon={Phone} onClick={() => onHelp('copyPhone')} className="!justify-start">
                {app.supportPhone} <Copy className="ml-auto h-3.5 w-3.5 text-slate-400" />
              </Button>
              <Button icon={Send} onClick={() => onHelp('telegram')} className="!justify-start">Telegram: @{app.supportTelegram}</Button>
            </div>
          </Card>
        </div>

        <div className="mt-4 flex flex-col gap-3">
          <Collapsible icon={Bug} title="Xatolar jurnali va ma'lumotlar papkasi">
            <p className="text-sm text-slate-500">Xato va ogohlantirishlar IshonchLogs yig'uvchisiga yuboriladi (manzil berilgan bo'lsa).</p>
            <p className="mt-2 break-all text-sm text-slate-500">{app.dataFolder}</p>
            <div className="mt-3 flex flex-wrap gap-2">
              <Button icon={Bug} onClick={() => onHelp('problemLog')}>Yig'uvchi sozlamalari</Button>
              <Button icon={FolderOpen} onClick={() => onHelp('dataFolder')}>Papkani ochish</Button>
              <Button icon={Info} onClick={() => onHelp('about')}>Dastur haqida</Button>
            </div>
          </Collapsible>

          <Collapsible icon={Keyboard} title="Tezkor tugmalar">
            <div className="grid grid-cols-1 gap-x-8 gap-y-1.5 text-sm text-slate-600 dark:text-slate-300 md:grid-cols-2">
              {[
                ['Ctrl+K', 'Baza yoki amal qidirish'],
                ['Enter / ikki marta bosish', 'Tanlangan bazani 1C da ochish'],
                ['Ctrl+P', 'Bazani tepaga qadash'],
                ['Ctrl+bosish', 'Shu qiymat bo\'yicha filtr'],
                ['Ctrl+Tab, Ctrl+W', 'Tablar: keyingisi, yopish'],
                ['Ctrl+T', 'Bosh sahifa'],
                ['Ctrl + g\'ildirak', 'Masshtab'],
                ['Esc', 'Qidiruvni tozalash'],
              ].map(([k, v]) => (
                <div key={k} className="flex justify-between gap-4 border-b border-slate-100 py-1 dark:border-slate-800">
                  <span className="font-medium">{k}</span><span className="text-slate-500">{v}</span>
                </div>
              ))}
            </div>
          </Collapsible>
        </div>
      </Section>
    </div>
  );
}
