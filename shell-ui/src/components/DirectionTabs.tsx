import type { ReactNode } from 'react';
import type { SectionId } from '../lib/actions';
import { itemView, isItemOn, type Direction, type DirectionItem } from '../lib/directions';
import type { ReportTabId } from '../lib/reportKinds';
import { cx } from './ui';

/** Yo'nalish ichidagi hamma hisobot va vositalar — sahifa tepasida tab bo'lib (chap menyuda faqat yo'nalishning o'zi). */
export function DirectionTabs({ direction, section, report, onPick, children }: {
  direction: Direction;
  section: SectionId;
  report: ReportTabId;
  onPick: (item: DirectionItem) => void;
  /** O'ng tomonda (masalan, baza tanlash ro'yxati). */
  children?: ReactNode;
}) {
  return (
    <div className="mb-4 flex flex-wrap items-center gap-x-4 gap-y-2">
      <div className="flex items-center gap-2 text-sm font-semibold text-slate-700 dark:text-slate-200">
        <direction.icon className="h-4 w-4 text-brand-600" aria-hidden /> {direction.title}
      </div>
      <div className="flex flex-wrap rounded-xl border border-slate-200 bg-white p-1 shadow-sm dark:border-slate-800 dark:bg-slate-900" role="tablist" aria-label={direction.title}>
        {direction.items.map((item) => {
          const v = itemView(item);
          const on = isItemOn(item, section, report);
          return (
            <button key={v.key} role="tab" aria-selected={on} title={v.hint} onClick={() => onPick(item)}
              className={cx('flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-sm font-medium transition-colors',
                on ? 'bg-brand-600 text-white shadow-sm' : 'text-slate-600 hover:bg-slate-100 dark:text-slate-300 dark:hover:bg-slate-800')}>
              <v.icon className="h-4 w-4" aria-hidden /> {v.title}
            </button>
          );
        })}
      </div>
      {children && <div className="ml-auto">{children}</div>}
    </div>
  );
}
