import { AlertOctagon, AlertTriangle, CheckCircle2, Info } from 'lucide-react';
import type { CheckItem, CheckLevel, CheckReport } from '../lib/types';
import { formatMoney } from '../lib/format';
import { Card, cx } from './ui';

export const levelMeta: Record<CheckLevel, { title: string; icon: typeof Info; tone: string; chip: string }> = {
  error: { title: 'Xatolar', icon: AlertOctagon, tone: 'text-red-600 dark:text-red-400', chip: 'bg-red-100 text-red-700 dark:bg-red-500/15 dark:text-red-300' },
  warn: { title: 'Ogohlantirishlar', icon: AlertTriangle, tone: 'text-amber-600 dark:text-amber-400', chip: 'bg-amber-100 text-amber-800 dark:bg-amber-500/15 dark:text-amber-300' },
  info: { title: 'Ma\'lumot uchun', icon: Info, tone: 'text-sky-600 dark:text-sky-400', chip: 'bg-sky-100 text-sky-700 dark:bg-sky-500/15 dark:text-sky-300' },
  ok: { title: 'Joyida', icon: CheckCircle2, tone: 'text-emerald-600 dark:text-emerald-400', chip: 'bg-emerald-100 text-emerald-700 dark:bg-emerald-500/15 dark:text-emerald-300' },
};

const order: CheckLevel[] = ['error', 'warn', 'info', 'ok'];

function Item({ item }: { item: CheckItem }) {
  const m = levelMeta[item.level];
  return (
    <div className="border-b border-slate-100 px-4 py-3 last:border-0 dark:border-slate-800">
      <div className="flex items-start gap-2.5">
        <m.icon className={cx('mt-0.5 h-4 w-4 shrink-0', m.tone)} />
        <div className="min-w-0 flex-1">
          <div className="font-medium text-slate-900 dark:text-white">{item.title}</div>
          {item.detail && <p className="mt-0.5 text-sm text-slate-500 dark:text-slate-400">{item.detail}</p>}
          {item.columns && item.rows && item.rows.length > 0 && (
            <table className="mt-2 w-full max-w-2xl text-xs">
              <thead>
                <tr className="text-slate-400">{item.columns.map((c, i) => <th key={i} className={cx('py-1 pr-3 font-medium', i > 0 ? 'text-right' : 'text-left')}>{c}</th>)}</tr>
              </thead>
              <tbody>
                {item.rows.map((r, i) => (
                  <tr key={i} className="border-t border-slate-100 dark:border-slate-800">
                    {r.map((v, j) => <td key={j} className={cx('py-1 pr-3 text-slate-700 dark:text-slate-300', j > 0 && 'text-right tabular-nums')}>{v}</td>)}
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>
      </div>
    </div>
  );
}

/** Bitta baza tekshiruvi natijasi: darajalar bo'yicha guruhlangan. */
export function CheckView({ report }: { report: CheckReport }) {
  const counts = order.map((l) => [l, report.items.filter((i) => i.level === l).length] as const);
  return (
    <Card className="flex min-h-0 flex-1 flex-col overflow-hidden">
      <div className="flex flex-wrap items-center gap-2 border-b border-slate-200 px-4 py-3 dark:border-slate-800">
        <div className="mr-auto">
          <h2 className="font-semibold text-slate-900 dark:text-white">Baza tekshiruvi</h2>
          <p className="text-xs text-slate-500">
            {report.date.split('-').reverse().join('.')} holatiga · hisoblar rejasi: {report.chart} · manba: {report.source} · kassa + bank: {formatMoney(report.moneyBalance)}
          </p>
        </div>
        {counts.filter(([, n]) => n > 0).map(([l, n]) => (
          <span key={l} className={cx('rounded-full px-2.5 py-1 text-xs font-medium', levelMeta[l].chip)}>{levelMeta[l].title}: {n}</span>
        ))}
      </div>
      <div className="min-h-0 flex-1 overflow-auto">
        {order.map((l) => {
          const list = report.items.filter((i) => i.level === l);
          if (list.length === 0) return null;
          return (
            <section key={l}>
              <h3 className={cx('sticky top-0 z-10 bg-slate-50 px-4 py-1.5 text-xs font-semibold uppercase tracking-wide dark:bg-slate-900', levelMeta[l].tone)}>
                {levelMeta[l].title}
              </h3>
              {list.map((i) => <Item key={i.key} item={i} />)}
            </section>
          );
        })}
      </div>
      <p className="border-t border-slate-200 px-4 py-2 text-xs text-slate-400 dark:border-slate-800">
        Qoidalarga asoslangan tekshiruv (AI siz) — 1C ga hech narsa yozilmaydi. Tuzatishni 1C ning o'zida qiling.
      </p>
    </Card>
  );
}
