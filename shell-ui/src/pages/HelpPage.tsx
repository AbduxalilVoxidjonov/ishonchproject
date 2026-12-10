import { useState, type ReactNode } from 'react';
import { Bug, ChevronDown, Copy, Database, Download, FolderOpen, Info, KeyRound, Keyboard, Phone, RefreshCw, Send, Settings2, ShieldCheck, Wrench, type LucideIcon } from 'lucide-react';
import type { AppInfo, BaseInfo, HelpAction, UpdateStatus } from '../lib/types';
import { Button, Card, PageHeader, cx } from '../components/ui';
import { IntegrationsCards } from '../components/IntegrationsCards';
import { OneCConnections } from '../components/OneCConnections';
import { KeyPasswords } from '../components/KeyPasswords';

type SettingsTab = 'onec' | 'keys' | 'access' | 'app';
const TAB_KEY = 'ishonch.settingsTab';
const settingsTabs: [SettingsTab, string, LucideIcon][] = [
  ['onec', '1C bazalari', Database],
  ['keys', 'Kalitlar paroli', KeyRound],
  ['access', 'Ruxsatlar va ulanishlar', ShieldCheck],
  ['app', 'Dastur', Info],
];

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="mt-6 first:mt-0">
      {title && <h2 className="mb-2 px-1 text-[11px] font-semibold uppercase tracking-wider text-slate-500">{title}</h2>}
      {children}
    </section>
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

export function HelpPage({ app, update, bases, selected, focusBaseId = null, onHelp, onCheckUpdate, onInstallUpdate, onSaveUpdateToken }: {
  onSaveUpdateToken: (token: string) => void;
  app: AppInfo;
  update: UpdateStatus;
  bases: BaseInfo[];
  selected: BaseInfo | null;
  /** Shu bazaning 1C ulanish kartasi ochiq ko'rsatiladi (Hisobotlardagi «1C ulanish» dan kelinganda). */
  focusBaseId?: number | null;
  onHelp: (a: HelpAction) => void;
  onCheckUpdate: () => void;
  onInstallUpdate: () => void;
}) {
  const full = app.full !== false;
  // To'liq nusxada sozlamalar uch tabga bo'lingan — sahifa pastga cho'zilib ketmasin; oxirgi ochilgan tab eslab qolinadi
  const [tab, setTabRaw] = useState<SettingsTab>(() => {
    if (focusBaseId !== null) return 'onec';
    try { const t = localStorage.getItem(TAB_KEY); return settingsTabs.some(([id]) => id === t) ? (t as SettingsTab) : 'onec'; } catch { return 'onec'; }
  });
  const setTab = (t: SettingsTab) => { setTabRaw(t); try { localStorage.setItem(TAB_KEY, t); } catch { /* saqlanmasa ham ishlaydi */ } };

  return (
    <div className="pb-6">
      <PageHeader title={full ? 'Sozlamalar' : 'Yangilanish'} subtitle={`${app.name} · versiya ${app.version}`} />

      {full && (
        <div className="mb-4 inline-flex rounded-xl border border-slate-200 bg-white p-1 shadow-sm dark:border-slate-800 dark:bg-slate-900" role="tablist" aria-label="Sozlamalar">
          {settingsTabs.map(([id, title, Icon]) => (
            <button key={id} role="tab" aria-selected={tab === id} onClick={() => setTab(id)}
              className={cx('flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-sm font-medium transition-colors',
                tab === id ? 'bg-brand-600 text-white shadow-sm' : 'text-slate-600 hover:bg-slate-100 dark:text-slate-300 dark:hover:bg-slate-800')}>
              <Icon className="h-4 w-4" aria-hidden /> {title}
            </button>
          ))}
        </div>
      )}

      {full && tab === 'onec' && <OneCConnections bases={bases} selected={selected} focus={focusBaseId} mac={app.platform === 'mac'} />}

      {full && tab === 'keys' && <KeyPasswords />}

      {full && tab === 'access' && <div className="grid grid-cols-1 gap-4 md:grid-cols-2 2xl:grid-cols-3"><IntegrationsCards /></div>}

      {(!full || tab === 'app') && <Section title={full ? '' : 'Dastur'}>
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
      </Section>}
    </div>
  );
}
