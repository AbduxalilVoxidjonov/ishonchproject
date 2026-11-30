import type { ReactNode } from 'react';
import { cx } from './ui';

/** Excel ko'rinishidagi jadval ustuni. */
export interface SheetColumn<T> {
  key: string;
  title: string;
  /** Kenglik (px yoki CSS qiymati). */
  width?: number | string;
  /** Raqamlar — o'ngga, bir xil kenglikdagi raqamlar bilan. */
  numeric?: boolean;
  cell: (row: T) => ReactNode;
  /** Pastki «Jami» qatori uchun. */
  total?: ReactNode;
}

/**
 * Excel ga o'xshash jadval: kulrang sarlavha (yopishqoq), chapda qator raqamlari, har katak chegarali, raqamlar o'ngda,
 * tanlangan qator och ko'k. Pastda ixtiyoriy «Jami» qatori. Faqat ko'rsatadi — ma'lumot va saralash chaqiruvchida.
 */
export function SheetTable<T>({
  rows, columns, rowKey, selected, onSelect, rowTone, empty, className, size = 'md', totalLabel = 'Jami', fit = false, minWidth = 1150,
}: {
  rows: T[];
  columns: SheetColumn<T>[];
  rowKey: (row: T) => string;
  selected?: string | null;
  onSelect?: (row: T) => void;
  rowTone?: (row: T) => 'muted' | 'warn' | 'bad' | 'picked' | undefined;
  empty?: ReactNode;
  className?: string;
  /** lg — kattaroq shrift va qator balandligi (asosiy ro'yxatlar uchun). */
  size?: 'md' | 'lg';
  /** «Jami» qatorining birinchi bo'sh katagidagi yozuv. */
  totalLabel?: string;
  /** Jadval kengligi konteynerga sig'adi (yon skrol yo'q): kenglik berilmagan ustun qolgan joyni oladi, matn qatorga o'raladi. */
  fit?: boolean;
  /** fit da jadvalning eng kam kengligi (px): undan tor bo'lsa yon skrol chiqadi. */
  minWidth?: number;
}) {
  const lg = size === 'lg';
  const hasTotal = columns.some((c) => c.total !== undefined);
  const head = cx('sticky top-0 z-10 whitespace-nowrap border border-slate-300 bg-slate-100 text-left font-semibold text-slate-700 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-200',
    lg ? 'px-3 py-2.5 text-[13px]' : 'px-2 py-1.5 text-xs');
  const cellB = cx('border border-slate-200 dark:border-slate-700', lg ? 'px-3 py-2' : 'px-2 py-1');
  return (
    <div className={cx('overflow-auto rounded-lg border border-slate-300 bg-white dark:border-slate-700 dark:bg-slate-900', className)}>
      <table className={cx('w-full border-collapse text-slate-800 dark:text-slate-100', lg ? 'text-[14.5px]' : 'text-[13px]', fit && 'table-fixed')} style={fit ? { minWidth } : undefined}>
        <colgroup>
          <col style={{ width: lg ? 52 : 44 }} />
          {columns.map((c) => <col key={c.key} style={c.width !== undefined ? { width: c.width } : undefined} />)}
        </colgroup>
        <thead>
          <tr>
            <th className={cx(head, 'left-0 text-center text-slate-400')}>#</th>
            {columns.map((c) => <th key={c.key} className={cx(head, c.numeric && 'text-right')}>{c.title}</th>)}
          </tr>
        </thead>
        <tbody>
          {rows.length === 0 && (
            <tr><td colSpan={columns.length + 1} className="px-3 py-8 text-center text-sm text-slate-500">{empty ?? 'Ma\'lumot yo\'q'}</td></tr>
          )}
          {rows.map((r, i) => {
            const k = rowKey(r);
            const tone = rowTone?.(r);
            const isSel = selected === k;
            return (
              <tr
                key={k}
                onClick={onSelect ? () => onSelect(r) : undefined}
                className={cx(
                  onSelect && 'cursor-pointer',
                  isSel ? 'bg-sky-100 dark:bg-sky-500/20' : 'hover:bg-slate-50 dark:hover:bg-slate-800/60',
                  !isSel && tone === 'muted' && 'text-slate-400',
                  !isSel && tone === 'warn' && 'bg-amber-50/70 dark:bg-amber-500/10',
                  !isSel && tone === 'bad' && 'bg-red-50/70 dark:bg-red-500/10',
                  !isSel && tone === 'picked' && 'bg-sky-50 dark:bg-sky-500/15',
                )}
              >
                <td className={cx(cellB, 'bg-slate-50 text-center text-xs text-slate-400 dark:bg-slate-800/60')}>{i + 1}</td>
                {columns.map((c) => (
                  <td key={c.key} className={cx(cellB, c.numeric && 'text-right tabular-nums', fit && !c.numeric ? 'whitespace-normal break-words' : 'truncate')}>{c.cell(r)}</td>
                ))}
              </tr>
            );
          })}
        </tbody>
        {hasTotal && rows.length > 0 && (
          <tfoot>
            <tr className="sticky bottom-0 bg-slate-100 font-semibold dark:bg-slate-800">
              <td className={cellB} />
              {columns.map((c, i) => (
                <td key={c.key} className={cx(cellB, c.numeric && 'text-right tabular-nums')}>{c.total ?? (i === 0 ? totalLabel : null)}</td>
              ))}
            </tr>
          </tfoot>
        )}
      </table>
    </div>
  );
}
