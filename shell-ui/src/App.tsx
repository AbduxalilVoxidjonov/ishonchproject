import { useCallback, useEffect, useMemo, useState } from 'react';
import { AlertTriangle, ArrowLeftRight, Loader2 } from 'lucide-react';
import { bridge, getState } from './lib/bridge';
import { actions, releaseSections, sectionIds, setPlatform, type ActionDef, type SectionId } from './lib/actions';
import type { BaseInfo, ColumnFilter, HelpAction, ShellState, UpdateStatus } from './lib/types';
import { Sidebar } from './components/Sidebar';
import { TopBar } from './components/TopBar';
import { CommandPalette } from './components/CommandPalette';
import { Toasts, type Toast, type Tone } from './components/Toasts';
import { BasesPage } from './pages/BasesPage';
import { HelpPage } from './pages/HelpPage';
import { ReportsPage } from './pages/ReportsPage';
import { AiPage } from './pages/AiPage';
import { UnsellablePage } from './pages/UnsellablePage';
import { EposReceiptsPage } from './pages/EposReceiptsPage';
import { JournalPage } from './pages/JournalPage';
import { TodayPage } from './pages/TodayPage';
import { DocJobPage } from './pages/DocJobPage';
import { MultiOsvPage } from './pages/MultiOsvPage';
import { ownPageKinds, reportKindIds, type ReportTabId } from './lib/reportKinds';
import { directionOf, general, type Direction, type DirectionItem } from './lib/directions';
import { BasePickerDialog } from './components/BaseSwitcher';
import { DirectionTabs } from './components/DirectionTabs';

// Brauzer xotirasi faqat shu kompyuterdagi kichik qulayliklar uchun (mavzu, oxirgi bo'lim); bo'lmasa ham ishlaydi.
const store = {
  get(key: string) { try { return localStorage.getItem(key); } catch { return null; } },
  set(key: string, value: string) { try { localStorage.setItem(key, value); } catch { /* yozilmasa ham ishlaydi */ } },
};

const openOneC = actions.find((a) => a.key === 'oneC')!;

const isSection = (s: string | null): s is SectionId => sectionIds.includes(s as SectionId);

export default function App() {
  const [state, setState] = useState<ShellState | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [section, setSectionRaw] = useState<SectionId>(() => {
    const saved = store.get('ishonch.section');
    return isSection(saved) ? saved : 'bases';
  });
  const [query, setQuery] = useState('');
  const [filter, setFilter] = useState<ColumnFilter | null>(null);
  const [palette, setPalette] = useState(false);
  const [toasts, setToasts] = useState<Toast[]>([]);
  const [bannerHidden, setBannerHidden] = useState(false);
  const [dark, setDark] = useState(() => {
    const saved = store.get('ishonch.theme');
    return saved ? saved === 'dark' : window.matchMedia?.('(prefers-color-scheme: dark)').matches ?? false;
  });

  // Hisobotlardan «1C ulanish» bosilganda — sozlamalarda shu bazaning kartasi ochiladi
  const [connFocus, setConnFocus] = useState<number | null>(null);
  const setSection = (s: SectionId) => { setSectionRaw(s); store.set('ishonch.section', s); setConnFocus(null); };

  // Hisobotlar sahifasida ochiq tur — chap menyudagi yo'nalishlardan tanlanadi
  const [report, setReportRaw] = useState<ReportTabId>(() => {
    const saved = store.get('ishonch.report') as ReportTabId | null;
    return saved && reportKindIds.includes(saved) ? saved : 'trialBalance';
  });
  const openReport = (r: ReportTabId) => { setReportRaw(r); store.set('ishonch.report', r); setSection('reports'); };
  // Yo'nalish ichidagi tab ochiladi va shu yo'nalishda oxirgi ochilgani sifatida eslab qolinadi
  // Yo'nalish bosilganda avval o'rtada baza tanlash oynasi ochiladi; baza tanlangach — yo'nalishning o'zi
  const [pendingDir, setPendingDir] = useState<Direction | null>(null);
  // Menyudagi «Bazani almashtirish» bosilganda — baza tanlash oynasi (yo'nalish ochilmaydi, faqat baza almashadi)
  const [switching, setSwitching] = useState(false);
  /*
   * Yo'nalishlarning 1C bazasi — bitta, hamma yo'nalish uchun: yo'nalish birinchi bosilganda tanlanadi, keyin istalgan yo'nalishda
   * shu baza ishlaydi. Almashtirish — ochiq yo'nalishni yana bir marta bosish. Umumiy tanlovga (Bazalar sahifasi) bog'liq emas.
   */
  const [dirBaseId, setDirBaseIdRaw] = useState<number | null>(() => {
    const v = Number(store.get('ishonch.dirBase'));
    return Number.isInteger(v) && v > 0 ? v : null;
  });
  const setDirBaseId = (id: number) => { setDirBaseIdRaw(id); store.set('ishonch.dirBase', String(id)); };
  const openItem = (d: Direction, item: DirectionItem) => {
    store.set(`ishonch.dir.${d.id}`, String(d.items.indexOf(item)));
    if ('report' in item) openReport(item.report); else setSection(item.section);
  };
  const openDirection = (d: Direction) => {
    const last = Number(store.get(`ishonch.dir.${d.id}`));
    openItem(d, d.items[Number.isInteger(last) && d.items[last] ? last : 0]);
  };

  useEffect(() => {
    document.documentElement.classList.toggle('dark', dark);
    store.set('ishonch.theme', dark ? 'dark' : 'light');
  }, [dark]);

  const toast = useCallback((text: string, tone: Tone = 'info') => {
    const id = Date.now() + Math.random();
    setToasts((t) => [...t.slice(-3), { id, text, tone }]);
    setTimeout(() => setToasts((t) => t.filter((x) => x.id !== id)), tone === 'error' ? 6000 : 3000);
  }, []);

  const call = useCallback(async (method: string, args?: Record<string, unknown>) => {
    try { return await bridge.call(method, args); }
    catch (e) { toast(e instanceof Error ? e.message : String(e), 'error'); return undefined; }
  }, [toast]);

  // Boshlang'ich holat va C# dan keladigan hodisalar
  useEffect(() => {
    getState().then((st) => { setPlatform(st.app.platform ?? 'windows'); setState(st); }).catch((e) => setLoadError(e instanceof Error ? e.message : String(e)));
    const offs = [
      bridge.on('state.changed', (d) => setState(d as ShellState)),
      bridge.on('update.status', (d) => {
        setBannerHidden(false);
        setState((s) => (s ? { ...s, update: d as UpdateStatus } : s));
      }),
      bridge.on('notice', (d) => {
        const n = d as { text: string; tone?: Tone };
        toast(n.text, n.tone ?? 'info');
      }),
      bridge.on('navigate', (d) => {
        const s = (d as { section?: string }).section ?? null;
        if (isSection(s)) { setSectionRaw(s); store.set('ishonch.section', s); }
      }),
      bridge.on('base.selected', (d) => setState((s) => (s ? { ...s, selectedId: (d as { id: number }).id } : s))),
    ];
    return () => offs.forEach((off) => off());
  }, [toast]);

  // Ctrl+K — qidiruv palitrasi
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); setPalette((p) => !p); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  const selected = useMemo(() => state?.bases.find((b) => b.id === state.selectedId) ?? null, [state]);
  // Ochiq yo'nalish (Boshqa — umumiy, uning bazasi yo'q) va uning bazasi; yo'nalish ichida sahifalar shu bazani oladi
  const curDir = state?.app.full !== false ? directionOf(section, report) : null;
  const baseDir = curDir && curDir.id !== general.id ? curDir : null;
  const dirBase = state?.bases.find((b) => b.id === dirBaseId) ?? null;
  const pageBase = baseDir ? dirBase : selected;

  const selectBase = useCallback((b: BaseInfo) => {
    setState((s) => (s ? { ...s, selectedId: b.id } : s));
    void call('base.select', { id: b.id });
  }, [call]);

  // Bazalar ro'yxatida qatordan tashqariga bosilsa — tanlov bekor bo'ladi (tepadagi baza nomi ham yo'qoladi)
  const clearBase = useCallback(() => {
    setState((s) => (s && s.selectedId !== null ? { ...s, selectedId: null } : s));
    void call('base.unselect');
  }, [call]);

  const run = useCallback(async (a: ActionDef, base?: BaseInfo) => {
    const target = base ?? selected;
    const r = a.run;
    if (r.kind === 'app') { await call('app.open', { target: r.target }); return; }
    if (r.kind === 'baseOptional' && !target) { await call('app.open', { target: r.fallback }); return; }
    if (!target) {
      toast('Avval ro\'yxatdan bazani tanlang', 'info');
      setSection('bases');
      return;
    }
    if (base) selectBase(base);
    await call('base.open', { id: target.id, action: r.action });
  }, [call, selected, selectBase, toast]);

  const togglePin = useCallback((b: BaseInfo) => { void call('base.pin', { id: b.id, pinned: b.pinOrder === null }); }, [call]);

  const copy = useCallback(async (text: string) => {
    if (await call('clipboard.copy', { text }) !== undefined) toast('Nusxalandi', 'success');
  }, [call, toast]);

  const help = useCallback(async (action: HelpAction) => {
    await call('help.run', { action });
    if (action === 'copyPhone') toast('Telefon raqami nusxalandi', 'success');
  }, [call, toast]);

  // Reliz ko'rinishi: faqat bazalar, E-POS cheklari, sotilmaydigan kodlar va sozlamalar
  const full = state?.app.full !== false;
  useEffect(() => {
    if (state && !full && !releaseSections.includes(section)) setSection('bases');
  }, [state, full, section]); // eslint-disable-line react-hooks/exhaustive-deps

  if (loadError) {
    return (
      <div className="grid h-full place-items-center p-8 text-center">
        <div>
          <AlertTriangle className="mx-auto h-8 w-8 text-amber-500" />
          <p className="mt-3 text-slate-700 dark:text-slate-200">Interfeys ma'lumotlarini olib bo'lmadi: {loadError}</p>
        </div>
      </div>
    );
  }
  if (!state) {
    return <div className="grid h-full place-items-center"><Loader2 className="h-6 w-6 animate-spin text-brand-500" /></div>;
  }

  return (
    <div className="flex h-full">
      <Sidebar
        section={section}
        report={report}
        onSection={setSection}
        onReport={openReport}
        onTool={(a) => void run(a)}
        version={state.app.version}
        dark={dark}
        onToggleTheme={() => setDark((d) => !d)}
        updateAvailable={!!state.update.banner}
        full={full}
      />
      <div className="flex min-w-0 flex-1 flex-col">
        <TopBar
          selected={pageBase}
          onPickBase={() => (baseDir ? setPendingDir(baseDir) : setSection('bases'))}
          onOpenPalette={() => setPalette(true)}
          banner={bannerHidden ? null : state.update.banner}
          onInstallUpdate={() => void call('update.install')}
          onDismissBanner={() => setBannerHidden(true)}
        />
        <main className="flex min-h-0 flex-1 flex-col overflow-auto p-5">
          {/* To'liq nusxa: yo'nalish ichida — uning hamma hisobot va vositalari tepada tab bo'lib */}
          {full && (() => {
            const d = directionOf(section, report);
            return d && (
              <div className="w-full shrink-0">
                <DirectionTabs direction={d} section={section} report={report} onPick={(item) => openItem(d, item)} />
              </div>
            );
          })()}
          <div className="min-h-0 flex-1">
          {section === 'bases' && (
            <BasesPage
              bases={state.bases}
              selected={selected}
              query={query}
              setQuery={setQuery}
              filter={filter}
              setFilter={setFilter}
              onSelect={selectBase}
              onClearSelection={() => { if (selected) clearBase(); }}
              onRun={(a, b) => void run(a, b)}
              onTogglePin={togglePin}
              onReload={() => void call('bases.reload').then(() => toast('Ro\'yxat qayta yuklandi', 'success'))}
              onOpenFile={() => void call('bases.openFile')}
              onCopy={(t) => void copy(t)}
            />
          )}
          {section === 'today' && <TodayPage selected={selected} onPickBase={() => setSection('bases')} onOpenSettings={() => setSection('help')} onNotify={toast} />}
          {section === 'reports' && report === 'multiOsv' && <MultiOsvPage kind="osv" onNotify={toast} />}
          {section === 'reports' && report === 'vedomost' && <MultiOsvPage kind="vedomost" onNotify={toast} />}
          {section === 'reports' && report === 'materialCom' && <MultiOsvPage kind="material" onNotify={toast} />}
          {section === 'reports' && report === 'dtkt' && <MultiOsvPage kind="dtkt" onNotify={toast} />}
          {section === 'reports' && (report === 'bankPost' || report === 'purchaseFill') && (
            <DocJobPage kind={report} selected={pageBase}
              onOpenConnection={() => { const b = pageBase; setSection('help'); if (b) setConnFocus(b.id); }} onCopy={(t) => void copy(t)} onNotify={toast} />
          )}
          {section === 'reports' && !ownPageKinds.includes(report) && (
            <ReportsPage kind={report} selected={pageBase}
              onOpenConnection={() => { const b = pageBase; setSection('help'); if (b) setConnFocus(b.id); }} onCopy={(t) => void copy(t)} onNotify={toast} />
          )}
          {section === 'unsellable' && <UnsellablePage onCopy={(t) => void copy(t)} onNotify={toast} />}
          {section === 'epos' && <EposReceiptsPage onCopy={(t) => void copy(t)} onNotify={toast} />}
          {section === 'journal' && <JournalPage />}
          {/* AI sahifasi doim joyida (yashiriladi): boshqa bo'limga o'tib qaytganda suhbat saqlanadi */}
          {full && (
            <div className={section === 'ai' ? 'h-full' : 'hidden'}>
              <AiPage active={section === 'ai'} selected={selected} onOpenSettings={() => setSection('help')} />
            </div>
          )}
          {section === 'help' && (
            <HelpPage
              app={state.app}
              update={state.update}
              bases={state.bases}
              selected={selected}
              focusBaseId={connFocus}
              onHelp={(a) => void help(a)}
              onCheckUpdate={() => void call('update.check')}
              onInstallUpdate={() => void call('update.install')}
              onSaveUpdateToken={(token) => void call('update.setToken', { token })}
            />
          )}
          </div>
        </main>
      </div>

      {palette && (
        <CommandPalette
          bases={state.bases}
          selected={selected}
          onClose={() => setPalette(false)}
          onSelectBase={(b) => { selectBase(b); setSection('bases'); }}
          onOpenBase={(b) => void run(openOneC, b)}
          onRun={(a) => void run(a)}
        />
      )}
      {/* Yo'nalish bosilganda — yoki yo'nalish ochiq-u, baza tanlanmagan bo'lsa — «Qaysi baza bilan ishlaysiz?» */}
      {full && (() => {
        const needBase = !!baseDir && !dirBase;
        if (!pendingDir && !switching && !needBase) return null;
        const dir = pendingDir ?? baseDir;
        const close = () => { setPendingDir(null); setSwitching(false); };
        return (
          <BasePickerDialog title={dir?.title ?? "Yo'nalishlar"} icon={dir?.icon ?? ArrowLeftRight} bases={state.bases} selected={dirBase}
            onPick={(b) => { setDirBaseId(b.id); if (pendingDir && pendingDir.id !== baseDir?.id) openDirection(pendingDir); close(); }}
            onOpenSettings={() => { close(); store.set('ishonch.settingsTab', 'onec'); setSection('help'); }}
            onCancel={() => { close(); if (needBase) setSection('bases'); }} />
        );
      })()}
      <Toasts items={toasts} />
    </div>
  );
}
