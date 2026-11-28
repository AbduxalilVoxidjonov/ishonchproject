import type { ReportColumn, ReportRow, ReportTable } from './types';

const money = new Intl.NumberFormat('ru-RU', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** 1C dagidek: «1 234 567,89». */
export const formatMoney = (n: number) => money.format(n);

/** "2026-10-01" → "01.10.2026" */
export const formatDate = (iso: string) => {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(iso);
  return m ? `${m[3]}.${m[2]}.${m[1]}` : iso;
};

export function formatCell(col: ReportColumn, v: ReportRow[string]): string {
  if (v === null || v === undefined || v === '' || typeof v === 'boolean') return '';
  if (col.kind === 'money' && typeof v === 'number') return v === 0 ? '' : formatMoney(v);
  if (col.kind === 'date' && typeof v === 'string') return formatDate(v);
  return String(v);
}

/** Excel'ga qo'yish uchun TSV: sonlar bo'shliqsiz, vergul bilan («1234567,89»), sanalar dd.MM.yyyy. */
export function toTsv(t: ReportTable): string {
  const cell = (c: ReportColumn, v: ReportRow[string]) => {
    if (v === null || v === undefined || typeof v === 'boolean') return '';
    if (c.kind === 'money' && typeof v === 'number') return v.toFixed(2).replace('.', ',');
    if (c.kind === 'date' && typeof v === 'string') return formatDate(v);
    return String(v).replace(/[\t\r\n]+/g, ' ');
  };
  const lines = [t.columns.map((c) => c.title).join('\t')];
  for (const r of t.rows) lines.push(t.columns.map((c) => cell(c, r[c.key])).join('\t'));
  if (t.totals) lines.push(t.columns.map((c) => cell(c, t.totals![c.key])).join('\t'));
  return lines.join('\r\n');
}

const pad = (n: number) => String(n).padStart(2, '0');
export const isoDate = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;

/** Oy boshi va oxiri (offset: 0 — joriy oy, -1 — o'tgan oy). */
export function monthRange(offset: number, today = new Date()): { from: string; to: string } {
  const first = new Date(today.getFullYear(), today.getMonth() + offset, 1);
  const last = new Date(first.getFullYear(), first.getMonth() + 1, 0);
  return { from: isoDate(first), to: isoDate(last) };
}
