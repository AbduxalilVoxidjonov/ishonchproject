import { ArrowUpRight, Ban, BarChart3, Receipt, History, Home, ListChecks, Moon, Settings, Sparkles, Sun, Users, type LucideIcon } from 'lucide-react';
import { tools, type ActionDef, type SectionId } from '../lib/actions';
import { cx } from './ui';

/**
 * Chap menyu: to'q yashil fon, ikki guruh — «Asosiy» (bosh sahifa, bazalar, AI, tarix) va «Yo'nalishlar» (hisobotlar,
 * tekshiruvlar, vositalar), pastda «Sozlamalar». Tor oynada faqat belgilar qoladi.
 */
export function Sidebar({
  section, onSection, onTool, version, dark, onToggleTheme, updateAvailable,
}: {
  section: SectionId;
  onSection: (s: SectionId) => void;
  onTool: (a: ActionDef) => void;
  version: string;
  dark: boolean;
  onToggleTheme: () => void;
  updateAvailable: boolean;
}) {
  const base = 'group relative flex w-full items-center gap-3 rounded-lg px-3 py-2 text-left text-[13.5px] font-medium transition-colors';
  const idle = 'text-slate-200/85 hover:bg-side-hover hover:text-white';
  const active = 'bg-side-active text-white';

  const page = (id: SectionId, title: string, Icon: LucideIcon, badge?: boolean) => (
    <button
      key={id}
      onClick={() => onSection(id)}
      title={title}
      aria-current={section === id ? 'page' : undefined}
      className={cx(base, section === id ? active : idle)}
    >
      <Icon className={cx('h-[17px] w-[17px] shrink-0', section === id ? 'text-brand-300' : 'text-side-muted group-hover:text-slate-100')} aria-hidden />
      <span className="truncate max-lg:hidden">{title}</span>
      {badge && <span className="ml-auto h-2 w-2 rounded-full bg-emerald-400 max-lg:absolute max-lg:right-2 max-lg:top-2" />}
    </button>
  );

  const heading = (text: string) => (
    <>
      <div className="mb-1 mt-5 px-3 text-[11px] font-semibold uppercase tracking-wider text-side-muted max-lg:hidden">{text}</div>
      <div className="my-2 border-t border-side-border lg:hidden" />
    </>
  );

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
        {heading('Asosiy')}
        {page('today', 'Bosh sahifa', Home)}
        {page('bases', 'Bazalar', Users)}
        {page('ai', 'AI yordamchi', Sparkles)}
        {page('journal', 'Tarix', History)}

        {heading('Yo\'nalishlar')}
        {page('reports', 'Hisobotlar', BarChart3)}
        {page('checks', 'Hamma firmalar', ListChecks)}
        {page('epos', 'E-POS cheklari', Receipt)}
        {page('unsellable', 'Sotilmaydigan kodlar', Ban)}
        {tools.map((t) => {
          const Icon = t.icon;
          return (
            <button key={t.key} onClick={() => onTool(t)} title={`${t.title} — ${t.description}`} className={cx(base, idle)}>
              <Icon className="h-[17px] w-[17px] shrink-0 text-side-muted group-hover:text-slate-100" aria-hidden />
              <span className="truncate max-lg:hidden">{t.short ?? t.title}</span>
              <ArrowUpRight className="absolute right-2 h-3.5 w-3.5 opacity-0 transition-opacity group-hover:opacity-60 max-lg:hidden" aria-hidden />
            </button>
          );
        })}
      </nav>

      <div className="flex flex-col gap-1 border-t border-side-border pt-3">
        {page('help', 'Sozlamalar', Settings, updateAvailable)}
        <div className="mt-2 flex items-center justify-between px-2 max-lg:flex-col max-lg:gap-2">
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
