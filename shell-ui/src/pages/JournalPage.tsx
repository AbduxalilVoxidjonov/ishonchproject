import { useEffect, useMemo, useState } from 'react';
import { History, RefreshCw } from 'lucide-react';
import { bridge } from '../lib/bridge';
import type { JournalEntry } from '../lib/types';
import { Button, Card, PageHeader, cx } from '../components/ui';

const kindText: Record<string, string> = {
  '1c.write': '1C ga yozish', act: 'Akt sverka', export: 'Excel', telegram: 'Telegram', 'checks.batch': 'Tekshiruv', settings: 'Sozlama',
};

const statusCls = (s: string) =>
  s === 'done' || s === 'created' ? 'text-emerald-600 dark:text-emerald-400' : s === 'skipped' ? 'text-amber-600 dark:text-amber-400' : s === 'failed' ? 'text-red-600 dark:text-red-400' : 'text-slate-500';

/** Amallar tarixi: 1C ga yozilganlar, saqlangan hujjatlar, Telegramga yuborilganlar, sozlama o'zgarishlari (kunlar bo'yicha). */
export function JournalPage() {
  const [items, setItems] = useState<JournalEntry[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = () => bridge.call<JournalEntry[]>('journal.list').then((x) => { setItems(x); setError(null); })
    .catch((e) => setError(e instanceof Error ? e.message : String(e)));
  useEffect(() => { void load(); }, []);

  const days = useMemo(() => {
    const map = new Map<string, JournalEntry[]>();
    for (const e of items ?? []) {
      const d = e.time.slice(0, 10);
      map.set(d, [...(map.get(d) ?? []), e]);
    }
    return [...map.entries()];
  }, [items]);

  return (
    <div className="mx-auto max-w-4xl">
      <PageHeader title="Tarix" subtitle="Dastur 1C ga yozgan, saqlagan va yuborgan narsalar — shu kompyuterda">
        <Button icon={RefreshCw} onClick={() => void load()}>Yangilash</Button>
      </PageHeader>
      {error && <p className="mb-3 text-sm text-red-600">{error}</p>}
      {items && items.length === 0 && (
        <Card className="p-8 text-center text-sm text-slate-500"><History className="mx-auto mb-2 h-6 w-6 text-slate-400" />Hali yozuv yo'q.</Card>
      )}
      <div className="space-y-4">
        {days.map(([day, list]) => (
          <Card key={day} className="overflow-hidden">
            <h2 className="border-b border-slate-200 bg-slate-50 px-4 py-2 text-xs font-semibold text-slate-500 dark:border-slate-800 dark:bg-slate-900">
              {day.split('-').reverse().join('.')}
            </h2>
            {list.map((e, i) => (
              <div key={i} className="flex items-start gap-3 border-b border-slate-100 px-4 py-2.5 text-sm last:border-0 dark:border-slate-800">
                <span className="w-12 shrink-0 tabular-nums text-slate-400">{e.time.slice(11, 16)}</span>
                <span className="w-28 shrink-0 text-xs font-medium uppercase tracking-wide text-slate-500">{kindText[e.kind] ?? e.kind}</span>
                <div className="min-w-0 flex-1">
                  <div className="text-slate-800 dark:text-slate-100">{e.title}</div>
                  {(e.base || e.detail) && <div className="truncate text-xs text-slate-500" title={e.detail}>{[e.base, e.detail].filter(Boolean).join(' · ')}</div>}
                </div>
                <span className={cx('shrink-0 text-xs font-medium', statusCls(e.status))}>{e.status}</span>
              </div>
            ))}
          </Card>
        ))}
      </div>
    </div>
  );
}
