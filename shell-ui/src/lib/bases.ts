import type { BaseInfo, ColumnFilter, FilterColumn } from './types';

export const columnNames: Record<FilterColumn, string> = {
  no: '№',
  firm: 'Firma',
  inn: 'INN',
  accountant: 'Buxgalter',
  db: 'Baza',
};

export function columnValue(b: BaseInfo, column: FilterColumn): string {
  switch (column) {
    case 'no': return b.no?.toString() ?? '';
    case 'firm': return b.firm;
    case 'inn': return b.inn;
    case 'accountant': return b.accountant;
    case 'db': return b.db;
  }
}

const lower = (s: string) => s.toLocaleLowerCase('uz');

/**
 * Qidiruv: bir nechta so'z yozilsa — hammasi (har biri istalgan maydonda) mos kelishi kerak, masalan «baza8 Артамонов».
 * Ustun filtri — aniq qiymat (katta-kichik harf farqsiz).
 * Tartib: qadalganlar (qadalgan tartibda) → № bo'yicha → firma nomi bo'yicha.
 */
export function filterBases(bases: BaseInfo[], query: string, filter: ColumnFilter | null): BaseInfo[] {
  const words = lower(query).split(/\s+/).filter(Boolean);
  const matches = (b: BaseInfo) => {
    if (filter && lower(columnValue(b, filter.column)) !== lower(filter.value)) return false;
    if (words.length === 0) return true;
    const fields = [b.firm, b.inn, b.accountant, b.db, b.server, b.sector, b.no?.toString() ?? ''].map(lower);
    return words.every((w) => fields.some((f) => f.includes(w)));
  };
  return bases.filter(matches).sort(compareBases);
}

export function compareBases(a: BaseInfo, b: BaseInfo): number {
  const pa = a.pinOrder ?? Number.MAX_SAFE_INTEGER;
  const pb = b.pinOrder ?? Number.MAX_SAFE_INTEGER;
  if (pa !== pb) return pa - pb;
  const na = a.no ?? Number.MAX_SAFE_INTEGER;
  const nb = b.no ?? Number.MAX_SAFE_INTEGER;
  if (na !== nb) return na - nb;
  return a.firm.localeCompare(b.firm, 'uz', { sensitivity: 'base' });
}

/** Firma nomidan 1–2 harfli belgi (avatar uchun). */
export function initials(firm: string): string {
  const words = firm.replace(/[«»"'`]/g, ' ').split(/\s+/).filter((w) => w.length > 1 && !/^(mchj|ooo|xk|ok|qk)$/i.test(w));
  const letters = words.slice(0, 2).map((w) => w[0]).join('');
  return (letters || firm.slice(0, 1) || '?').toLocaleUpperCase('uz');
}
