import { LifeBuoy, Moon, Sun } from 'lucide-react';
import { sections, type SectionId } from '../lib/actions';
import { cx } from './ui';

export function Sidebar({
  section, onSection, version, dark, onToggleTheme, updateAvailable,
}: {
  section: SectionId;
  onSection: (s: SectionId) => void;
  version: string;
  dark: boolean;
  onToggleTheme: () => void;
  updateAvailable: boolean;
}) {
  const item = (id: SectionId, title: string, Icon: typeof LifeBuoy, badge?: boolean) => (
    <button
      key={id}
      onClick={() => onSection(id)}
      title={title}
      aria-current={section === id ? 'page' : undefined}
      className={cx(
        'group relative flex w-full items-center gap-3 rounded-lg px-3 py-2 text-left text-sm font-medium transition-colors',
        section === id
          ? 'bg-brand-50 text-brand-700 dark:bg-brand-500/15 dark:text-brand-300'
          : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900 dark:text-slate-400 dark:hover:bg-slate-800 dark:hover:text-white',
      )}
    >
      {section === id && <span className="absolute left-0 top-1.5 h-[calc(100%-12px)] w-1 rounded-r bg-brand-600" />}
      <Icon className="h-[18px] w-[18px] shrink-0" aria-hidden />
      <span className="truncate max-lg:hidden">{title}</span>
      {badge && <span className="ml-auto h-2 w-2 rounded-full bg-emerald-500 max-lg:absolute max-lg:right-2 max-lg:top-2" />}
    </button>
  );

  return (
    <aside className="flex w-60 shrink-0 flex-col border-r border-slate-200 bg-white px-3 py-4 dark:border-slate-800 dark:bg-slate-950 max-lg:w-16 max-lg:px-2">
      <div className="mb-6 flex items-center gap-2.5 px-2">
        <div className="grid h-9 w-9 shrink-0 place-items-center rounded-lg bg-gradient-to-br from-brand-500 to-brand-700 text-base font-bold text-white shadow-sm">
          I
        </div>
        <div className="min-w-0 max-lg:hidden">
          <div className="truncate text-[15px] font-semibold text-slate-900 dark:text-white">Ishonch</div>
          <div className="truncate text-xs text-slate-500 dark:text-slate-400">1C va soliq boshqaruvi</div>
        </div>
      </div>

      <nav className="flex flex-1 flex-col gap-1" aria-label="Bo'limlar">
        {sections.map((s) => item(s.id, s.title, s.icon))}
      </nav>

      <div className="flex flex-col gap-1 border-t border-slate-200 pt-3 dark:border-slate-800">
        {item('help', 'Yordam va sozlamalar', LifeBuoy, updateAvailable)}
        <div className="mt-2 flex items-center justify-between px-2 max-lg:flex-col max-lg:gap-2">
          <span className="text-xs text-slate-400 max-lg:hidden">v{version}</span>
          <button
            onClick={onToggleTheme}
            title={dark ? 'Yorug\' rejim' : 'Qorong\'i rejim'}
            className="rounded-lg p-1.5 text-slate-500 hover:bg-slate-100 hover:text-slate-900 dark:hover:bg-slate-800 dark:hover:text-white"
          >
            {dark ? <Sun className="h-4 w-4" /> : <Moon className="h-4 w-4" />}
          </button>
        </div>
      </div>
    </aside>
  );
}
