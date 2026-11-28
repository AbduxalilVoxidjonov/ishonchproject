import { Info } from 'lucide-react';
import { actionsIn, type ActionDef, type SectionDef } from '../lib/actions';
import type { BaseInfo } from '../lib/types';
import { ActionCard } from '../components/ActionCard';
import { PageHeader } from '../components/ui';

export function ModulePage({ section, selected, onRun, onPickBase }: {
  section: SectionDef;
  selected: BaseInfo | null;
  onRun: (a: ActionDef) => void;
  onPickBase: () => void;
}) {
  const list = actionsIn(section.id);
  const needs = list.some((a) => a.run.kind === 'base');
  return (
    <div className="mx-auto max-w-5xl">
      <PageHeader title={section.title} subtitle={section.subtitle} />
      {needs && !selected && (
        <div className="mb-5 flex items-center gap-3 rounded-xl border border-amber-200 bg-amber-50 px-4 py-3 text-sm text-amber-800 dark:border-amber-500/30 dark:bg-amber-500/10 dark:text-amber-300">
          <Info className="h-4 w-4 shrink-0" />
          Bu bo'limdagi ba'zi ishlar uchun baza kerak.
          <button onClick={onPickBase} className="ml-auto font-semibold underline-offset-2 hover:underline">Bazani tanlash</button>
        </div>
      )}
      <div className="grid grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3">
        {list.map((a) => <ActionCard key={a.key} action={a} selected={selected} onRun={onRun} />)}
      </div>
    </div>
  );
}
