import { describe, expect, it } from 'vitest';
import { formatCell, formatDate, monthRange, toTsv } from './format';
import type { ReportTable } from './types';

describe('format', () => {
  it('summa 1C dagidek, nol bo\'sh', () => {
    const col = { key: 'a', title: 'A', kind: 'money' as const };
    expect(formatCell(col, 1234567.891).replace(/\s/g, ' ')).toBe('1 234 567,89');
    expect(formatCell(col, 0)).toBe('');
    expect(formatCell(col, -50.5).replace(/\s/g, ' ')).toBe('-50,50');
  });

  it('sana', () => {
    expect(formatDate('2026-10-01')).toBe('01.10.2026');
    expect(formatCell({ key: 'd', title: 'D', kind: 'date' }, '2026-10-02')).toBe('02.10.2026');
  });

  it('oy oralig\'i, o\'tgan oy yil chegarasidan o\'tadi', () => {
    expect(monthRange(-1, new Date(2026, 0, 15))).toEqual({ from: '2025-12-01', to: '2025-12-31' });
    expect(monthRange(0, new Date(2028, 1, 10))).toEqual({ from: '2028-02-01', to: '2028-02-29' });
  });

  it('TSV: sarlavha, qatorlar, jami; tab va yangi qator tozalanadi', () => {
    const t: ReportTable = {
      title: 'T', subtitle: '', notes: [],
      columns: [{ key: 'p', title: 'Kontragent', kind: 'text' }, { key: 'n', title: 'Sof', kind: 'money' }],
      rows: [{ p: 'A\tB', n: 1234.5 }],
      totals: { p: 'Jami', n: 1234.5 },
    };
    expect(toTsv(t)).toBe('Kontragent\tSof\r\nA B\t1234,50\r\nJami\t1234,50');
  });
});
