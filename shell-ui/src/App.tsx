import { useCallback, useEffect, useMemo, useState } from 'react';
import { AlertTriangle, Loader2 } from 'lucide-react';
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
import { ChecksPage } from './pages/ChecksPage';
import { JournalPage } from './pages/JournalPage';
import { TodayPage } from './pages/TodayPage';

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

  const setSection = (s: SectionId) => { setSectionRaw(s); store.set('ishonch.section', s); };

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

  const selectBase = useCallback((b: BaseInfo) => {
    setState((s) => (s ? { ...s, selectedId: b.id } : s));
    void call('base.select', { id: b.id });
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
        onSection={setSection}
        onTool={(a) => void run(a)}
        version={state.app.version}
        dark={dark}
        onToggleTheme={() => setDark((d) => !d)}
        updateAvailable={!!state.update.banner}
        full={full}
      />
      <div className="flex min-w-0 flex-1 flex-col">
        <TopBar
          selected={selected}
          onPickBase={() => setSection('bases')}
          onOpenPalette={() => setPalette(true)}
          banner={bannerHidden ? null : state.update.banner}
          onInstallUpdate={() => void call('update.install')}
          onDismissBanner={() => setBannerHidden(true)}
        />
        <main className="min-h-0 flex-1 overflow-auto p-5">
          {section === 'bases' && (
            <BasesPage
              bases={state.bases}
              selected={selected}
              query={query}
              setQuery={setQuery}
              filter={filter}
              setFilter={setFilter}
              onSelect={selectBase}
              onRun={(a, b) => void run(a, b)}
              onTogglePin={togglePin}
              onReload={() => void call('bases.reload').then(() => toast('Ro\'yxat qayta yuklandi', 'success'))}
              onOpenFile={() => void call('bases.openFile')}
              onCopy={(t) => void copy(t)}
            />
          )}
          {section === 'today' && <TodayPage selected={selected} onPickBase={() => setSection('bases')} onOpenSettings={() => setSection('help')} onNotify={toast} />}
          {section === 'reports' && (
            <ReportsPage platform={state.app.platform} selected={selected} onPickBase={() => setSection('bases')} onCopy={(t) => void copy(t)} onNotify={toast} />
          )}
          {section === 'unsellable' && <UnsellablePage onCopy={(t) => void copy(t)} onNotify={toast} />}
          {section === 'epos' && <EposReceiptsPage onCopy={(t) => void copy(t)} onNotify={toast} />}
          {/* Hamma firmalar tekshiruvi ham joyida qoladi — uzoq jarayon boshqa bo'limga o'tganda ham ko'rinib tursin */}
          {full && <div className={section === 'checks' ? 'h-full' : 'hidden'}><ChecksPage onNotify={toast} /></div>}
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
              onHelp={(a) => void help(a)}
              onCheckUpdate={() => void call('update.check')}
              onInstallUpdate={() => void call('update.install')}
              onSaveUpdateToken={(token) => void call('update.setToken', { token })}
            />
          )}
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
      <Toasts items={toasts} />
    </div>
  );
}
