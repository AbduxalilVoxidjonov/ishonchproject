// Sinov rejimi: interfeysni Windows va 1C'siz, oddiy brauzerda ishlab chiqish va tekshirish uchun.
// Haqiqiy dasturda ishlatilmaydi (WebView2 ichida bridge.ts haqiqiy ko'prikni tanlaydi).

import type { Bridge, EventHandler } from './bridge';
import type { BaseInfo, ShellState } from './types';

const firms = [
  ['Farg`Ona Ishonch Savdo', 'Abdullayev Sh.'],
  ['Artamonov Trade', 'Karimova D.'],
  ['Oltin Zargar MChJ', 'Abdullayev Sh.'],
  ['Green Market', 'Toshpo\'latov A.'],
  ['Navbahor Agro', 'Karimova D.'],
  ['Samarqand Textile', 'Yusupova M.'],
  ['Buxoro Qurilish', 'Toshpo\'latov A.'],
  ['Andijon Avto Servis', 'Yusupova M.'],
  ['Ishonch Pharm', 'Abdullayev Sh.'],
  ['Chirchiq Metall', 'Karimova D.'],
  ['Qo\'qon Non', 'Yusupova M.'],
  ['Silk Road Logistics', 'Toshpo\'latov A.'],
];

function sampleBases(): BaseInfo[] {
  const list: BaseInfo[] = firms.map(([firm, accountant], i) => ({
    id: i + 1,
    no: i + 1,
    firm,
    inn: String(301_000_100 + i * 7919),
    accountant,
    db: `baza${String(i + 1).padStart(2, '0')}`,
    server: 'tas-1cbuxapp-01',
    sector: i % 3 === 0 ? 'Savdo' : i % 3 === 1 ? 'Xizmat' : 'Ishlab chiqarish',
    url: `http://tas-1cbuxapp-01/baza${String(i + 1).padStart(2, '0')}/`,
    pinOrder: null,
  }));
  list.push({
    id: 99, no: null, firm: 'Sinov bazasi', inn: '', accountant: '', db: 'TestDB11', server: 'tas-1cbuxapp-01',
    sector: '', url: 'http://tas-1cbuxapp-01/TestDB11/', pinOrder: null,
  });
  list[2].pinOrder = 0;
  return list;
}

export function createMock(): Bridge {
  const state: ShellState = {
    app: {
      name: 'Ishonch-Abduxalil',
      version: '0.15.0',
      supportPhone: '+998 95 313 44 47',
      supportTelegram: 'ishonchabduxalil',
      dataFolder: 'C:\\Users\\buxgalter\\AppData\\Roaming\\Ishonch',
    },
    bases: sampleBases(),
    selectedId: 1,
    update: { checking: false, banner: null },
  };
  const handlers = new Map<string, Set<EventHandler>>();
  const emit = (event: string, data: unknown) => handlers.get(event)?.forEach((h) => h(data));
  const notice = (text: string) => emit('notice', { text, tone: 'info' });

  const methods: Record<string, (a: Record<string, unknown>) => unknown> = {
    'state.get': () => structuredClone(state),
    'base.select': (a) => { state.selectedId = Number(a.id); return null; },
    'base.pin': (a) => {
      const id = Number(a.id);
      const pinned = state.bases.filter((b) => b.pinOrder !== null && b.id !== id)
        .sort((x, y) => x.pinOrder! - y.pinOrder!);
      state.bases.forEach((b) => (b.pinOrder = null));
      pinned.forEach((b, i) => (b.pinOrder = i));
      if (a.pinned) state.bases.find((b) => b.id === id)!.pinOrder = pinned.length;
      emit('state.changed', structuredClone(state));
      return null;
    },
    'base.open': (a) => { notice(`Sinov rejimi: «${a.action}» — baza #${a.id}`); return null; },
    'app.open': (a) => { notice(`Sinov rejimi: «${a.target}» ochiladi`); return null; },
    'bases.reload': () => { emit('state.changed', structuredClone(state)); return null; },
    'bases.openFile': () => { notice('Sinov rejimi: bases.json Bloknotda ochiladi'); return null; },
    'update.check': () => {
      emit('update.status', { checking: true, banner: null });
      setTimeout(() => emit('update.status', { checking: false, banner: 'Yangi versiya 0.15.1 mavjud — yangilash uchun bosing' }), 900);
      return null;
    },
    'update.install': () => { notice('Sinov rejimi: yangilanish o\'rnatiladi'); return null; },
    'help.run': (a) => { notice(`Sinov rejimi: yordam — ${a.action}`); return null; },
    'clipboard.copy': () => null,
  };

  return {
    isMock: true,
    async call<T>(method: string, args: Record<string, unknown> = {}) {
      await new Promise((r) => setTimeout(r, 30));
      const fn = methods[method];
      if (!fn) throw new Error(`Noma'lum buyruq: ${method}`);
      return fn(args) as T;
    },
    on(event, handler) {
      if (!handlers.has(event)) handlers.set(event, new Set());
      handlers.get(event)!.add(handler);
      return () => handlers.get(event)?.delete(handler);
    },
  };
}
