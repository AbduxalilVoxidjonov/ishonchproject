// Sinov rejimi: interfeysni Windows va 1C'siz, oddiy brauzerda ishlab chiqish va tekshirish uchun.
// Haqiqiy dasturda ishlatilmaydi (WebView2 ichida bridge.ts haqiqiy ko'prikni tanlaydi).

import type { Bridge, EventHandler } from './bridge';
import type { BaseInfo, ReportTable, ShellState } from './types';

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

  const creds = new Map<number, { user: string; password: string | null; remember: boolean }>([[1, { user: 'Абдуллаев Ш.', password: 'x', remember: true }]]);

  const methods: Record<string, (a: Record<string, unknown>) => unknown> = {
    'onec.get': (a) => {
      const b = state.bases.find((x) => x.id === Number(a.id))!;
      const c = creds.get(b.id);
      return { oDataUrl: `${b.url}odata/standard.odata/`, user: c?.user ?? '', hasPassword: !!c?.password, remembered: !!c?.remember, canRemember: true };
    },
    'onec.save': (a) => {
      const id = Number(a.id);
      const old = creds.get(id);
      creds.set(id, { user: String(a.user).trim(), password: (a.password as string | undefined) ?? old?.password ?? null, remember: !!a.remember });
      return null;
    },
    'onec.test': (a) => {
      const c = creds.get(Number(a.id));
      if (c?.password === 'xato') throw new Error('Login yoki parol noto\'g\'ri (401).');
      return { ok: true, message: 'Ulandi. Nashr qilingan obyektlar: 412. Hisobotlar uchun: AccountingRegister_Хозрасчетный.', objects: 412 };
    },
    'report.run': (a) => sampleReport(String(a.kind), String(a.from), String(a.to)),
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

/** Sinov rejimi uchun namunaviy hisobotlar (haqiqiy 1C ma'lumoti emas). */
function sampleReport(kind: string, from: string, to: string): ReportTable {
  const period = `${from.split('-').reverse().join('.')} — ${to.split('-').reverse().join('.')}`;
  const m = (c: string, t: string) => ({ key: c, title: t, kind: 'money' as const });
  if (kind === 'trialBalance') {
    const acc = [
      ['0130', 'Asosiy vositalar', 85_000_000, 0, 0, 0],
      ['2910', 'Tovarlar omborda', 140_250_000, 0, 96_000_000, 112_400_000],
      ['4010', 'Xaridorlar va buyurtmachilar', 32_000_000, 0, 168_000_000, 151_500_000],
      ['5010', 'Kassa', 1_200_000, 0, 24_500_000, 25_100_000],
      ['5110', 'Hisob-kitob schyoti', 64_300_000, 0, 151_500_000, 118_250_000],
      ['6010', 'Yetkazib beruvchilar', 0, 47_750_000, 92_000_000, 96_000_000],
      ['6410', 'Byudjetga to\'lovlar (QQS)', 0, 6_000_000, 6_000_000, 18_000_000],
      ['8330', 'Ustav kapitali', 0, 268_000_000, 0, 0],
      ['9010', 'Sotish tushumi', 0, 0, 0, 150_000_000],
      ['9110', 'Sotilgan tovarlar tannarxi', 0, 0, 112_400_000, 0],
      ['8710', 'Taqsimlanmagan foyda', 0, 1_000_000, 20_850_000, 0],
    ] as const;
    const rows = acc.map(([code, name, od, oc, td, tc]) => {
      const bal = od - oc + td - tc;
      return { code, name, openDr: od, openCr: oc, turnDr: td, turnCr: tc, closeDr: bal > 0 ? bal : 0, closeCr: bal < 0 ? -bal : 0 };
    });
    const sum = (k: keyof (typeof rows)[number]) => rows.reduce((s, r) => s + (r[k] as number), 0);
    const totals = { code: '', name: 'Jami', openDr: sum('openDr'), openCr: sum('openCr'), turnDr: sum('turnDr'), turnCr: sum('turnCr'), closeDr: sum('closeDr'), closeCr: sum('closeCr') };
    const ok = totals.openDr === totals.openCr && totals.turnDr === totals.turnCr;
    return {
      title: 'Aylanma-saldo vedomosti (ОСВ)', subtitle: period,
      columns: [{ key: 'code', title: 'Hisob', kind: 'text' }, { key: 'name', title: 'Nomi', kind: 'text' },
        m('openDr', 'Boshl. Dt'), m('openCr', 'Boshl. Kt'), m('turnDr', 'Aylanma Dt'), m('turnCr', 'Aylanma Kt'), m('closeDr', 'Oxiri Dt'), m('closeCr', 'Oxiri Kt')],
      rows, totals, notes: [ok ? 'Balans to\'g\'ri: har bir bo\'limda Dt = Kt.' : 'Sinov ma\'lumoti: balans teng emas.', 'Sinov rejimi — namunaviy ma\'lumot.'],
    };
  }
  if (kind === 'cash' || kind === 'bank') {
    let bal = kind === 'cash' ? 1_200_000 : 64_300_000;
    const rows = [3, 6, 9, 14, 17, 21, 24, 28].map((d, i) => {
      const inn = (i % 3) * 2_500_000 + 1_000_000;
      const out = (i % 4) * 2_100_000 + (i === 5 && kind === 'cash' ? 9_000_000 : 0);
      const open = bal; bal = bal + inn - out;
      return { date: `${to.slice(0, 8)}${String(d).padStart(2, '0')}`, open, in: inn, out, close: bal, ...(bal < 0 ? { _tone: 'warn' as const } : {}) };
    });
    const neg = rows.filter((r) => r.close < 0).length;
    return {
      title: kind === 'cash' ? 'Kassa kunma-kun' : 'Bank kunma-kun', subtitle: period,
      columns: [{ key: 'date', title: 'Sana', kind: 'date' }, m('open', 'Kun boshi'), m('in', 'Kirim'), m('out', 'Chiqim'), m('close', 'Kun oxiri')],
      rows,
      totals: { date: 'Jami', open: rows[0].open, in: rows.reduce((s, r) => s + r.in, 0), out: rows.reduce((s, r) => s + r.out, 0), close: bal },
      notes: [neg ? `${neg} ta kunda kun oxiri qoldig'i manfiy — tekshiring.` : 'Manfiy qoldiqli kun yo\'q.', 'Sinov rejimi — namunaviy ma\'lumot.'],
    };
  }
  const parties: [string, string, number, number][] = [
    ['Green Market', '4010', 48_600_000, 0], ['Artamonov Trade', '6010', 0, 31_250_000], ['Navbahor Agro', '4010, 6010', 12_000_000, 4_500_000],
    ['Silk Road Logistics', '6010, 6310', 0, 9_800_000], ['Ishonch Pharm', '4010', 7_350_000, 0],
  ];
  const rows = parties.map(([party, accounts, dr, cr]) => ({ party, accounts, dr, cr, net: dr - cr }))
    .sort((a, b) => Math.abs(b.net) - Math.abs(a.net));
  const dr = rows.reduce((s, r) => s + r.dr, 0), cr = rows.reduce((s, r) => s + r.cr, 0);
  return {
    title: 'Debitor va kreditor qarzlar', subtitle: `${to.split('-').reverse().join('.')} holatiga · 4010, 4310, 6010, 6310`,
    columns: [{ key: 'party', title: 'Kontragent', kind: 'text' }, { key: 'accounts', title: 'Hisoblar', kind: 'text' },
      m('dr', 'Bizga qarz (Dt)'), m('cr', 'Bizning qarz (Kt)'), m('net', 'Sof')],
    rows, totals: { party: `Jami: ${rows.length} ta kontragent`, accounts: '', dr, cr, net: dr - cr },
    notes: ['Sof > 0 — kontragent bizga qarz; sof < 0 — biz kontragentga qarzmiz.', 'Sinov rejimi — namunaviy ma\'lumot.'],
  };
}
