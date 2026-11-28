import { describe, expect, it } from 'vitest';
import { filterBases, initials } from './bases';
import type { BaseInfo } from './types';

const b = (id: number, firm: string, extra: Partial<BaseInfo> = {}): BaseInfo => ({
  id, no: id, firm, inn: `30${id}`, accountant: 'Karimova D.', db: `baza${id}`, server: 'srv', sector: '',
  url: '', pinOrder: null, ...extra,
});

describe('filterBases', () => {
  const list = [
    b(3, 'Oltin Zargar'),
    b(1, 'Artamonov Trade', { accountant: 'Abdullayev Sh.' }),
    b(2, 'Green Market', { pinOrder: 0 }),
    b(4, 'Sinov', { no: null }),
  ];

  it('qadalganlar tepada, keyin № bo\'yicha, № siz oxirida', () => {
    expect(filterBases(list, '', null).map((x) => x.id)).toEqual([2, 1, 3, 4]);
  });

  it('bir nechta so\'z — hammasi mos kelishi kerak (har xil maydonlarda)', () => {
    expect(filterBases(list, 'baza1 abdullayev', null).map((x) => x.id)).toEqual([1]);
    expect(filterBases(list, 'baza1 karimova', null)).toEqual([]);
  });

  it('katta-kichik harf farqsiz', () => {
    expect(filterBases(list, 'OLTIN', null).map((x) => x.id)).toEqual([3]);
  });

  it('ustun filtri aniq qiymat bo\'yicha', () => {
    const r = filterBases(list, '', { column: 'accountant', value: 'karimova d.' });
    expect(r.map((x) => x.id)).toEqual([2, 3, 4]);
  });
});

describe('initials', () => {
  it('ikki so\'zdan bosh harflar, MChJ hisobga olinmaydi', () => {
    expect(initials('Oltin Zargar MChJ')).toBe('OZ');
    expect(initials('«Navbahor» Agro')).toBe('NA');
    expect(initials('X')).toBe('X');
  });
});
