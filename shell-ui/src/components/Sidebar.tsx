import { useState } from 'react';
import { ArrowLeftRight, Ban, ChevronDown, LayoutGrid, Receipt, Moon, RefreshCw, Settings, Sun, Users, type LucideIcon } from 'lucide-react';
import type { BaseInfo } from '../lib/types';
import { actions, type ActionDef, type SectionId } from '../lib/actions';
import { directions, general, type Direction } from '../lib/directions';
import { cx } from './ui';

/**
 * Chap menyu: to'q yashil fon. «Asosiy» (bazalar, tezkor amallar, yangilanish/sozlamalar) ostida — to'liq nusxada hisobotlar va
 * vositalar yo'nalishlar bo'yicha (har yo'nalish bitta band, ichidagilar sahifada tab bo'lib turadi); reliz ko'rinishida bitta «Yo'nalishlar» (E-POS, sotilmaydigan
 * kodlar): boshida yopiq, ochilsa — foydalanuvchi o'zi yopmaguncha ochiq qoladi (keyingi ishga tushishda ham). Baza amallari (markirovka, dovernis…) faqat o'ng paneldagi
 * baza kartasida — bu yerda takrorlanmaydi. Tor oynada faqat belgilar qoladi.
 */
const NAV_OPEN_KEY = 'ishonch.navOpen';
/** Yopilgan guruhlar: «Asosiy» ('main') va to'liq nusxadagi «Yo'nalishlar» ('dirs') — keyingi ishga tushishda ham shunday qoladi. */
const NAV_CLOSED_KEY = 'ishonch.navClosed';

export function Sidebar({
  section, onSection, activeDirection, onDirection, dirBase = null, onPickDirBase, onTool, version, dark, onToggleTheme, updateAvailable, full = true,
}: {
  section: SectionId;
  onSection: (s: SectionId) => void;
  /** Hozir ochiq sahifa tegishli yo'nalish (to'liq nusxa); bosilsa — yo'nalish ichidagi oxirgi ochilgan tab ochiladi. */
  activeDirection: string | null;
  onDirection: (d: Direction) => void;
  /** Yo'nalishlarning 1C bazasi (hammasi uchun bitta) va uni almashtirish — «Yo'nalishlar» ostida, birinchi band. */
  dirBase?: BaseInfo | null;
  onPickDirBase?: () => void;
  /** «Asosiy» dagi tezkor amallar (Main Ishonch, my.soliq.uz): bosilsa o'z tabi ochiladi. */
  onTool: (a: ActionDef) => void;
  version: string;
  dark: boolean;
  onToggleTheme: () => void;
  updateAvailable: boolean;
  /** false — reliz ko'rinishi: faqat bazalar, E-POS cheklari va sotilmaydigan kodlar. */
  full?: boolean;
}) {
  const [open, setOpen] = useState(() => {
    try { return localStorage.getItem(NAV_OPEN_KEY) === '1'; } catch { return false; }
  });
  const toggle = () => setOpen((v) => {
    try { localStorage.setItem(NAV_OPEN_KEY, v ? '0' : '1'); } catch { /* saqlanmasa ham ishlaydi */ }
    return !v;
  });

  const [closed, setClosed] = useState<string[]>(() => {
    try { return JSON.parse(localStorage.getItem(NAV_CLOSED_KEY) ?? '[]') as string[]; } catch { return []; }
  });
  const toggleDirection = (id: string) => setClosed((list) => {
    const next = list.includes(id) ? list.filter((x) => x !== id) : [...list, id];
    try { localStorage.setItem(NAV_CLOSED_KEY, JSON.stringify(next)); } catch { /* saqlanmasa ham ishlaydi */ }
    return next;
  });

  const base = 'group relative flex w-full items-center gap-3 rounded-lg px-3 py-2 text-left text-[13.5px] font-medium transition-colors';
  const idle = 'text-slate-200/85 hover:bg-side-hover hover:text-white';
  const active = 'bg-side-active text-white';

  const navButton = (key: string, title: string, Icon: LucideIcon, on: boolean, onClick: () => void, hint = title, badge?: boolean) => (
    <button
      key={key}
      onClick={onClick}
      title={hint}
      aria-current={on ? 'page' : undefined}
      className={cx(base, on ? active : idle)}
    >
      <Icon className={cx('h-[17px] w-[17px] shrink-0', on ? 'text-brand-300' : 'text-side-muted group-hover:text-slate-100')} aria-hidden />
      <span className="truncate max-lg:hidden">{title}</span>
      {badge && <span className="ml-auto h-2 w-2 rounded-full bg-emerald-400 max-lg:absolute max-lg:right-2 max-lg:top-2" />}
    </button>
  );
  const page = (id: SectionId, title: string, Icon: LucideIcon, badge?: boolean) =>
    navButton(id, title, Icon, section === id, () => onSection(id), title, badge);

  // Yig'iladigan guruh sarlavhasi; yopiq guruh ichida ochiq sahifa bo'lsa — sarlavha belgilanadi (qayerdaligi ko'rinsin)
  const groupHeader = (id: string, title: string, isOpen: boolean, hasActive: boolean, first = false) => (
    <button
      onClick={() => toggleDirection(id)}
      aria-expanded={isOpen}
      title={title}
      className={cx(
        'group relative mb-1 flex w-full items-center gap-2 rounded-lg px-3 py-1.5 text-left text-[11px] font-semibold uppercase tracking-wider transition-colors hover:bg-side-hover hover:text-white max-lg:mt-2 max-lg:justify-center max-lg:px-0 max-lg:py-1',
        first ? 'mt-3' : 'mt-4',
        !isOpen && hasActive ? 'bg-side-active text-white' : 'text-side-muted',
      )}
    >
      <span className="truncate max-lg:hidden">{title}</span>
      <ChevronDown className={cx('ml-auto h-3.5 w-3.5 shrink-0 transition-transform max-lg:ml-0', !isOpen && '-rotate-90')} aria-hidden />
    </button>
  );

  // To'liq nusxa: har yo'nalish — bitta band; ichidagi hisobot va vositalar sahifa tepasida tab bo'lib turadi
  const direction = (d: Direction) =>
    navButton(`d:${d.id}`, d.title, d.icon, activeDirection === d.id, () => onDirection(d), `${d.title} — ${d.items.length} ta bo'lim`);
  const mainOpen = !closed.includes('main');
  const dirsOpen = !closed.includes('dirs');

  // Tez-tez kerak bo'ladigan ikki amal bazalar ostida turadi: Main Ishonch (CRM) va my.soliq.uz (tanlangan baza firmasi uchun)
  const tool = (key: string, title: string) => {
    const a = actions.find((x) => x.key === key);
    if (!a) return null; // bu platformada yo'q (macOS)
    return (
      <button key={key} onClick={() => onTool(a)} title={`${a.title} — ${a.description}`} className={cx(base, idle)}>
        <a.icon className="h-[17px] w-[17px] shrink-0 text-side-muted group-hover:text-slate-100" aria-hidden />
        <span className="truncate max-lg:hidden">{title}</span>
      </button>
    );
  };

  return (
    <aside className="flex w-60 shrink-0 flex-col bg-side px-3 py-4 max-lg:w-16 max-lg:px-2">
      <div className="mb-2 flex items-center gap-2.5 px-2">
        <div className="grid h-9 w-9 shrink-0 place-items-center rounded-lg bg-brand-500 text-base font-bold text-white shadow-sm">I</div>
        <div className="min-w-0 max-lg:hidden">
          <div className="truncate text-[15px] font-semibold text-white">Ishonch</div>
          <div className="truncate text-xs text-side-muted">Buxgalter ish joyi</div>
        </div>
      </div>

      <nav className="flex min-h-0 flex-1 flex-col gap-0.5 overflow-y-auto" aria-label="Bo'limlar">
        {/* «Asosiy» ham yig'iladi (holati boshqa yo'nalishlar bilan birga eslab qolinadi) */}
        {groupHeader('main', 'Asosiy', mainOpen, section === 'bases', true)}
        {mainOpen && (
          <>
            {page('bases', 'Bazalar', Users)}
            {tool('didox', 'Didox')}
            {tool('soliq', 'my.soliq.uz')}
            {tool('cheklar', 'Soliqdan cheklarni yuklash')}
            {tool('crm', 'Main Ishonch')}
            {/* To'liq nusxada E-POS va sotilmaydigan kodlar «Asosiy» da (relizda — o'z guruhida, pastda) */}
            {full && page('epos', 'E-POS cheklari', Receipt)}
            {full && page('unsellable', 'Sotilmaydigan kodlar', Ban)}
            {tool('unmarkedCom', 'COM orqali markirovkasiz')}
            {tool('markedCom', 'COM orqali markirovkali')}
            {tool('elektr', 'Elektr (HET)')}
          </>
        )}
        {/* Relizda «Yangilanish» shu yerda; to'liq nusxada «Sozlamalar» menyuning eng pastida (versiya ustida) */}
        {!full && page('help', 'Yangilanish', RefreshCw, updateAvailable)}

        {full ? (
          <>
            {groupHeader('dirs', "Yo'nalishlar", dirsOpen, activeDirection !== null && activeDirection !== general.id)}
            {dirsOpen && onPickDirBase && (
              <button onClick={onPickDirBase} title={dirBase ? `Yo'nalishlar bazasi: ${dirBase.firm} · ${dirBase.db} — almashtirish` : "Yo'nalishlar uchun bazani tanlash"}
                className="group mb-1 flex w-full items-center gap-2.5 rounded-lg border border-side-border bg-white/[0.04] px-3 py-2 text-left transition-colors hover:border-brand-400/60 hover:bg-side-hover max-lg:justify-center max-lg:px-0">
                <ArrowLeftRight className="h-[17px] w-[17px] shrink-0 text-brand-300" aria-hidden />
                <span className="min-w-0 flex-1 max-lg:hidden">
                  <span className="block text-[10.5px] font-medium uppercase tracking-wider text-side-muted">Bazani almashtirish</span>
                  <span className="block truncate text-[13px] font-semibold text-white">{dirBase ? dirBase.firm : 'Baza tanlanmagan'}</span>
                </span>
              </button>
            )}
            {dirsOpen && directions.map(direction)}
            {/* Umumiy sahifalar — yo'nalishlardan tashqarida */}
            <div className="my-2 border-t border-side-border" />
            {direction(general)}
          </>
        ) : (
          <>
            <div className="my-2 border-t border-side-border lg:hidden" />
            <button
              onClick={toggle}
              aria-expanded={open}
              title={open ? "Yo'nalishlarni yopish" : "Yo'nalishlarni ochish"}
              className={cx(
                'group relative mb-1 mt-5 flex w-full items-center gap-2 rounded-lg px-3 py-1.5 text-left text-[11px] font-semibold uppercase tracking-wider transition-colors hover:bg-side-hover hover:text-white max-lg:mt-0 max-lg:justify-center max-lg:px-0 max-lg:py-2',
                // Yopiq turganda ochiq sahifa shu guruh ichida bo'lsa — sarlavha belgilanadi (qayerdaligi ko'rinsin)
                !open && section !== 'bases' && section !== 'help' ? 'bg-side-active text-white' : 'text-side-muted',
              )}
            >
              <LayoutGrid className="h-[17px] w-[17px] shrink-0 lg:hidden" aria-hidden />
              <span className="max-lg:hidden">Yo'nalishlar</span>
              <ChevronDown className={cx('ml-auto h-3.5 w-3.5 shrink-0 transition-transform max-lg:hidden', !open && '-rotate-90')} aria-hidden />
            </button>
            {open && (
              <>
                {page('epos', 'E-POS cheklari', Receipt)}
                {page('unsellable', 'Sotilmaydigan kodlar', Ban)}
              </>
            )}
          </>
        )}
      </nav>

      <div className="flex flex-col gap-1 border-t border-side-border pt-3">
        {full && page('help', 'Sozlamalar', Settings, updateAvailable)}
        <div className="flex items-center justify-between px-2 max-lg:flex-col max-lg:gap-2">
          <span className="text-xs text-side-muted max-lg:hidden">v{version}</span>
          <button
            onClick={onToggleTheme}
            title={dark ? 'Yorug\' rejim' : 'Qorong\'i rejim'}
            className="rounded-lg p-1.5 text-side-muted hover:bg-side-hover hover:text-white"
          >
            {dark ? <Sun className="h-4 w-4" /> : <Moon className="h-4 w-4" />}
          </button>
        </div>
      </div>
    </aside>
  );
}
