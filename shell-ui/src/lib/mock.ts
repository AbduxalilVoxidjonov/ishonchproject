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

  const reasons = ['sotilgan', 'boshqa STIR', 'topilmadi'];
  const unsellable = [
    ...Array.from({ length: 5 }, (_, i) => ({ code: `0104780001234${i}21Abc${i}`, firm: 'Green Market', inn: '301023857', db: 'baza04', warehouse: 'Asosiy sklad', name: 'Pivo Sarbast 0.5', product: 'Пиво Sarbast 0,5 л', reason: reasons[i % 3], time: `2026-10-0${i + 1} 1${i}:30` })),
    ...Array.from({ length: 3 }, (_, i) => ({ code: `0104600003355${i}21Xyz${i}`, firm: 'Oltin Zargar MChJ', inn: '301015938', db: 'baza03', warehouse: 'Do\'kon', name: 'Sigaret Pall Mall', product: '', reason: reasons[(i + 1) % 3], time: `2026-09-2${i} 09:15` })),
  ];
  const integrations = { aiConfigured: true, knowledgePath: 'C:\\Users\\buxgalter\\Obsidian\\1c', knowledgeFiles: 1856, telegramConfigured: true, telegramChatId: '-1001234567890' };
  const creds = new Map<number, { user: string; password: string | null; remember: boolean; mode: 'auto' | 'com' | 'odata'; comServer: string; comBase: string }>(
    [[1, { user: 'Абдуллаев Ш.', password: 'x', remember: true, mode: 'auto', comServer: '', comBase: '' }]]);
  let comRegistered = false;
  const comStatus = () => `1C 8.3.25.1374 (32-bit) o'rnatilgan. ${comRegistered ? 'COM ro\'yxatdan o\'tgan (32-bit)' : 'COM ro\'yxatdan o\'TMAGAN — «COM ni ro\'yxatdan o\'tkazish» ni bosing'}.`;

  const methods: Record<string, (a: Record<string, unknown>) => unknown> = {
    'onec.get': (a) => {
      const b = state.bases.find((x) => x.id === Number(a.id))!;
      const c = creds.get(b.id);
      return { oDataUrl: `${b.url}odata/standard.odata/`, user: c?.user ?? '', hasPassword: !!c?.password, remembered: !!c?.remember, canRemember: true,
        mode: c?.mode ?? 'auto', comServer: c?.comServer || b.server, comBase: c?.comBase || b.db, comStatus: comStatus() };
    },
    'onec.save': (a) => {
      const id = Number(a.id);
      const old = creds.get(id);
      creds.set(id, { user: String(a.user).trim(), password: (a.password as string | undefined) ?? old?.password ?? null, remember: !!a.remember,
        mode: (a.mode as 'auto' | 'com' | 'odata') ?? 'auto', comServer: String(a.comServer ?? ''), comBase: String(a.comBase ?? '') });
      return null;
    },
    'onec.test': (a) => {
      const c = creds.get(Number(a.id));
      if (c?.password === 'xato') throw new Error('Login yoki parol noto\'g\'ri (401).');
      const m = c?.mode ?? 'auto';
      const com = comRegistered ? 'COM ulandi: V83.COMConnector (32-bit). Hisobotlar uchun: Хозрасчетный.' : 'COM ishlamadi: comcntr.dll ro\'yxatdan o\'tmagan.';
      const od = 'OData ulandi: 412 ta obyekt. Hisobotlar uchun: AccountingRegister_Хозрасчетный.';
      const msg = m === 'com' ? com : m === 'odata' ? od : `${com} ${od} Hisobotlar ${comRegistered ? 'COM' : 'OData'} orqali olinadi.`;
      return { ok: m !== 'com' || comRegistered, message: msg, objects: 412 };
    },
    'onec.registerCom': () => { comRegistered = true; return { ok: true, message: 'Ro\'yxatdan o\'tdi: 1C 8.3.25.1374 (32-bit). ' + comStatus(), objects: 0 }; },
    'report.run': (a) => sampleReport(String(a.kind), String(a.from), String(a.to)),
    'settings.get': () => ({ ...integrations }),
    'ai.save': (a) => {
      if (typeof a.apiKey === 'string') {
        if (a.apiKey && !a.apiKey.startsWith('sk-ant-')) throw new Error('API kaliti noto\'g\'ri ko\'rinishda (sk-ant-… bilan boshlanadi).');
        integrations.aiConfigured = a.apiKey.length > 0;
      }
      if (typeof a.knowledgePath === 'string') { integrations.knowledgePath = a.knowledgePath; integrations.knowledgeFiles = a.knowledgePath ? 1856 : 0; }
      return { ...integrations };
    },
    'ai.reset': () => null,
    'ai.ask': async (a) => {
      await new Promise((r) => setTimeout(r, 700));
      const q = String(a.message).toLowerCase();
      if (q.includes('qarz')) {
        return {
          text: "**31.10.2026 holatiga** (manba: Debitor/kreditor qarzlar, 4010/4310/6010/6310):\n\n| Kontragent | Sof |\n|---|---|\n| Green Market | 48 600 000,00 |\n| Artamonov Trade | -31 250 000,00 |\n| Silk Road Logistics | -9 800 000,00 |\n\n- Bizga eng ko'p qarzdor: **Green Market** — 48,6 mln so'm.\n- Biz eng ko'p qarzmiz: **Artamonov Trade** — 31,25 mln so'm.\n\n_Sinov rejimi — namunaviy javob._",
          toolCalls: [{ name: 'debts', input: '{"date":"2026-10-31"}', isError: false, error: null }],
          stopReason: 'end_turn', inputTokens: 5200, outputTokens: 310,
        };
      }
      return {
        text: "Bilimlar bazasidan topildi (**Hujjatlar › Реализация товаров**):\n\n1. *Продажи → Реализация (акты, накладные)* → **Создать**.\n2. Kontragent, shartnoma va omborni tanlang, tovarlarni **Подбор** orqali qo'shing.\n3. **Провести** — provodkalar: `Дт 4010 Кт 9010` (tushum), `Дт 9110 Кт 2910` (tannarx), `Дт 9010 Кт 6410` (QQS).\n\n_Sinov rejimi — namunaviy javob._",
        toolCalls: [{ name: 'search_knowledge', input: '{"query":"реализация провести"}', isError: false, error: null }],
        stopReason: 'end_turn', inputTokens: 3100, outputTokens: 220,
      };
    },
    'telegram.save': (a) => {
      if (typeof a.token === 'string' && a.token) integrations.telegramConfigured = true;
      integrations.telegramChatId = String(a.chatId ?? '');
      return { ...integrations };
    },
    'telegram.test': () => ({ ok: true, message: 'Ulandi: @ishonch_bot. Sinov xabari yuborildi.' }),
    'telegram.send': () => null,
    'import.bankCreate': async (a) => {
      await new Promise((r) => setTimeout(r, 500));
      const lines = a.lines as number[];
      return {
        title: 'Bank ko\'chirmasi — 1C ga yozish natijasi', subtitle: `${lines.length} ta qoralama yaratildi, 0 ta yaratilmadi`,
        columns: [{ key: 'date', title: 'Sana', kind: 'date' }, { key: 'number', title: '№', kind: 'text' }, { key: 'amount', title: 'Summa', kind: 'money' },
          { key: 'status', title: 'Holat', kind: 'text' }, { key: 'doc', title: '1C hujjat №', kind: 'text' }, { key: 'message', title: 'Izoh', kind: 'text' }],
        rows: lines.map((l) => ({ date: '2026-10-03', number: String(15 + l), amount: 1500000, status: 'Yaratildi', doc: `0000-0000${77 + l}`, message: 'Qoralama yaratildi (kirim, Green Market).' })),
        totals: null,
        notes: ['Hujjatlar O\'TKAZILMAGAN (qoralama): 1C da ochib, shartnoma va QQS ni tekshirib, «Провести» qiling.', 'Sinov rejimi — 1C ga hech narsa yozilmadi.'],
      };
    },
    'unsellable.list': () => unsellable.map((c) => ({ ...c })),
    'unsellable.remove': (a) => {
      const keys = new Set((a.items as { inn: string; db: string; code: string }[]).map((k) => `${k.inn}|${k.db}|${k.code}`));
      for (let i = unsellable.length - 1; i >= 0; i--) if (keys.has(`${unsellable[i].inn}|${unsellable[i].db}|${unsellable[i].code}`)) unsellable.splice(i, 1);
      return null;
    },
    'import.receipts': () => ({
      title: 'Soliq cheklari — kunma-kun', subtitle: '03.10.2026 — 04.10.2026 · 3 ta chek',
      columns: [{ key: 'date', title: 'Sana', kind: 'date' }, { key: 'count', title: 'Cheklar', kind: 'text' }, { key: 'cash', title: 'Naqd', kind: 'money' },
        { key: 'card', title: 'Karta', kind: 'money' }, { key: 'total', title: 'Jami', kind: 'money' }, { key: 'vat', title: 'QQS', kind: 'money' }, { key: 'items', title: 'Tovar qatorlari', kind: 'text' }],
      rows: [
        { date: '2026-10-03', count: '2', cash: 30000, card: 15000.5, total: 45000.5, vat: 4821.49, items: '3' },
        { date: '2026-10-04', count: '1', cash: 5000, card: 0, total: 5000, vat: 535.71, items: '1' },
      ],
      totals: { date: 'Jami', count: '3', cash: 35000, card: 15000.5, total: 50000.5, vat: 5357.2, items: '4' },
      notes: ['Fiskal modullar: 2 ta.', 'Naqd + karta har kuni jamiga teng.', 'Bu oldindan ko\'rish: 1C ga yozilmadi.', 'Sinov rejimi — namunaviy ma\'lumot.'],
    }),
    'import.bank': () => ({
      title: 'Bank ko\'chirmasi — import oldidan', subtitle: 'Hisob 20208000100000001001 · 01.10.2026 — 31.10.2026',
      columns: [{ key: 'date', title: 'Sana', kind: 'date' }, { key: 'number', title: '№', kind: 'text' }, { key: 'dir', title: 'Yo\'nalish', kind: 'text' },
        { key: 'in', title: 'Kirim', kind: 'money' }, { key: 'out', title: 'Chiqim', kind: 'money' }, { key: 'party', title: 'Kontragent', kind: 'text' },
        { key: 'inn', title: 'INN', kind: 'text' }, { key: 'match', title: '1C da', kind: 'text' }, { key: 'purpose', title: 'To\'lov maqsadi', kind: 'text' }],
      rows: [
        { date: '2026-10-03', number: '15', dir: 'Kirim', in: 1500000, out: 0, party: 'Green Market', inn: '302222222', match: 'Topildi', purpose: 'Оплата по договору №7', _line: 0, _ready: true },
        { date: '2026-10-05', number: '16', dir: 'Chiqim', in: 0, out: 250000.5, party: 'Янги Хамкор', inn: '309999999', match: 'Yo\'q — yangi kontragent', purpose: 'Ижара тўлови', _tone: 'warn', _line: 1, _ready: false },
      ],
      totals: { date: 'Jami', number: '', dir: '', in: 1500000, out: 250000.5, party: '', inn: '', match: '', purpose: '' },
      notes: ['2 ta to\'lov: 1 kirim, 1 chiqim. Kodlash: Windows-1251.', '1 ta to\'lovning kontragenti 1C da INN bo\'yicha topilmadi (sariq qatorlar).',
        'Bu oldindan ko\'rish: 1C ga hali hech narsa yozilmadi. «1C da qoralama yaratish» — kontragenti topilganlar uchun o\'tkazilmagan hujjatlar.', 'Sinov rejimi — namunaviy ma\'lumot.'],
    }),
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
      return (await fn(args)) as T;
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
