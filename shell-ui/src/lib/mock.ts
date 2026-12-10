// Sinov rejimi: interfeysni Windows va 1C'siz, oddiy brauzerda ishlab chiqish va tekshirish uchun.
// Haqiqiy dasturda ishlatilmaydi (WebView2 ichida bridge.ts haqiqiy ko'prikni tanlaydi).

import type { Bridge, EventHandler } from './bridge';
import type { BaseInfo, ReportRow, ReportTable, ShellState } from './types';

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
      version: '0.16.0',
      supportPhone: '+998 95 313 44 47',
      supportTelegram: 'ishonchabduxalil',
      dataFolder: 'C:\\Users\\buxgalter\\AppData\\Roaming\\Ishonch',
      platform: (new URLSearchParams(location.search).get('platform') === 'mac' ? 'mac' : 'windows') as 'windows' | 'mac',
      full: new URLSearchParams(location.search).get('lite') === null, // ?lite — reliz ko'rinishi
    },
    bases: sampleBases(),
    selectedId: 1,
    update: { checking: false, banner: null },
  };
  const handlers = new Map<string, Set<EventHandler>>();
  const emit = (event: string, data: unknown) => handlers.get(event)?.forEach((h) => h(data));
  const notice = (text: string) => emit('notice', { text, tone: 'info' });

  const reasons = ['sotilgan', 'boshqa STIR', 'topilmadi'];
  const eposItem = (name: string, mxik: string, sum: number, label: string) => ({ name, classCode: mxik, qty: 1, sum, vatPercent: 12, vat: Math.round(sum * 12 / 112 * 100) / 100, label });
  const eposReceipts: import('./types').EposReceipt[] = [
    { id: 's3', kind: 'sale', time: '2026-11-30 10:42:11', firm: "Farg'Ona Ishonch Savdo", inn: '307829679', db: 'baza9', module: 'UZ210317300511', terminalId: 'UZ210317300511',
      receiptSeq: '1187', fiscalSign: '402118765530', fiscalTime: '20261130104211', qrUrl: 'https://ofd.soliq.uz/check?t=UZ210317300511&r=1187&c=20261130104211&s=402118765530',
      total: 2_450_000, cash: 0, card: 2_450_000, refundOf: null, refundedBy: null, legacy: false, source: 'ishonch', externalId: '',
      items: [eposItem('Кондиционер ARTEL ART-12HM', '08415100001000000', 1_850_000, '0104780069000012215AbCdEfGhIjKlM93abcd'),
        eposItem('Кулер для воды PREMIER WDBK53', '08418690001000000', 600_000, '0104780069000029215NoPqRsTuVwXyZ93efgh')] },
    { id: 's2', kind: 'sale', time: '2026-11-29 16:05:40', firm: 'Excellent Service Trade', inn: '308059584', db: 'baza14', module: 'UZ210317300544', terminalId: 'UZ210317300544',
      receiptSeq: '342', fiscalSign: '502299871204', fiscalTime: '20261129160540', qrUrl: '', total: 920_000, cash: 0, card: 920_000, refundOf: null, refundedBy: null, legacy: false, source: 'ishonch', externalId: '',
      items: [eposItem('Микроволновая печь PREMIER PRM-20MW', '08516500001000000', 920_000, '0104780069000036215QwErTyUiOpAsD93ijkl')] },
    { id: 'L1', kind: 'sale', time: '2026-11-20 12:00:03', firm: '', inn: '', db: 'baza30', module: '', terminalId: '', receiptSeq: '77', fiscalSign: '301122334455',
      fiscalTime: '', qrUrl: '', total: 150_000, cash: 0, card: 150_000, refundOf: null, refundedBy: null, legacy: true, source: 'ishonch', externalId: '', items: [] },
  ];
  const unsellable = [
    ...Array.from({ length: 5 }, (_, i) => ({ code: `0104780001234${i}21Abc${i}`, firm: 'Green Market', inn: '301023857', db: 'baza04', warehouse: 'Asosiy sklad', name: 'Pivo Sarbast 0.5', product: 'Пиво Sarbast 0,5 л', reason: reasons[i % 3], time: `2026-10-0${i + 1} 1${i}:30` })),
    ...Array.from({ length: 3 }, (_, i) => ({ code: `0104600003355${i}21Xyz${i}`, firm: 'Oltin Zargar MChJ', inn: '301015938', db: 'baza03', warehouse: 'Do\'kon', name: 'Sigaret Pall Mall', product: '', reason: reasons[(i + 1) % 3], time: `2026-09-2${i} 09:15` })),
  ];
  const integrations = { aiConfigured: true, knowledgePath: 'C:\\Users\\buxgalter\\Obsidian\\1c', knowledgeFiles: 1856, telegramConfigured: true, telegramChatId: '-1001234567890', allowWrite: false, digestTime: '', digestWeekdaysOnly: true };
  const journal: { time: string; kind: string; base: string; title: string; status: string; detail: string }[] = [];
  const now = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}T${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}:00`; };
  let lastBatch: unknown[] = [];
  const reminders: Record<string, unknown>[] = [
    { id: 'r1', title: 'QQS hisoboti va to\'lovi', repeat: 'monthly', day: 20, month: 1, date: null, shiftWeekend: true, notifyDaysBefore: 3, note: 'Barcha QQS to\'lovchi firmalar' },
    { id: 'r2', title: 'Ish haqi', repeat: 'monthly', day: 5, month: 1, date: null, shiftWeekend: true, notifyDaysBefore: 1, note: '' },
  ];
  const remState = () => {
    const now = new Date();
    const up = reminders.map((r) => {
      const d = new Date(now.getFullYear(), now.getMonth() + (now.getDate() > Number(r.day) ? 1 : 0), Number(r.day));
      return { id: r.id, title: r.title, due: `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`,
        daysLeft: Math.round((d.getTime() - new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()) / 864e5), note: r.note };
    }).sort((a, b) => a.daysLeft - b.daysLeft);
    return { all: reminders.slice(), upcoming: up };
  };
  const creds = new Map<number, { user: string; password: string | null; remember: boolean; mode: 'auto' | 'com' | 'odata' | 'web'; comServer: string; comBase: string }>(
    [[1, { user: 'Абдуллаев Ш.', password: 'x', remember: true, mode: 'auto', comServer: '', comBase: '' }]]);
  const mockKeys = [
    { serial: 'ABC123', title: '308808782 — STEP TOWARDS A BRIGHTER FUTURE MCHJ', file: 'DS308808782', expired: false, hasPassword: true, active: true },
    { serial: 'DEF456', title: '307500210 — BIG WORLD RETAIL MCHJ', file: 'DS307500210', expired: false, hasPassword: false, active: false },
  ];
  let comRegistered = false;
  const comStatus = () => `1C 8.3.25.1374 (64-bit) o'rnatilgan. Jami 2 ta platforma topildi. ${comRegistered ? 'COM ro\'yxatdan o\'tgan (64-bit)' : 'COM ro\'yxatdan o\'tmagan — muammo emas: comcntr.dll to\'g\'ridan-to\'g\'ri yuklanadi (administrator kerak emas)'}.`;

  /** Bank o'tkazish / Kirim to'ldirish namunaviy natijasi (bajarishda «Tayyor» → «O'tkazildi»). */
  const docJobSample = (title: string, write: boolean, docs: [string, string, number, string, string][]) => ({
    title: `${title} — ${write ? 'natija' : 'tekshiruv'}`,
    subtitle: write ? `${docs.filter((d) => d[3] === 'ready').length} ta o'tkazildi` : `${docs.filter((d) => d[3] === 'ready').length} ta tayyor, ${docs.filter((d) => d[3] !== 'ready').length} ta qo'lda`,
    columns: [{ key: 'date', title: 'Sana', kind: 'date' }, { key: 'number', title: '№', kind: 'text' }, { key: 'kind', title: 'Turi', kind: 'text' },
      { key: 'party', title: 'Kontragent', kind: 'text' }, { key: 'amount', title: 'Summa', kind: 'money' }, { key: 'status', title: 'Holat', kind: 'text' },
      { key: 'detail', title: 'Nima qilinadi / sabab', kind: 'text' }, { key: 'text', title: 'Izoh', kind: 'text' }],
    rows: docs.map(([kind, party, amount, st, detail], i) => {
      const status = write && st === 'ready' ? 'posted' : st;
      return {
        date: `2026-11-${String(3 + i).padStart(2, '0')}`, number: String(120 + i), kind, party, amount,
        status: { ready: 'Tayyor', posted: "O'tkazildi", manual: "Qo'lda" }[status], detail, text: '',
        _id: `00000000-0000-0000-0000-00000000000${i}`, _ready: status === 'ready', ...(status === 'manual' ? { _tone: 'warn' } : {}),
      };
    }),
    totals: null,
    notes: ["Sinov rejimi — namunaviy ma'lumot."],
  });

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
        mode: (a.mode as 'auto' | 'com' | 'odata' | 'web') ?? 'auto', comServer: String(a.comServer ?? ''), comBase: String(a.comBase ?? '') });
      return null;
    },
    'onec.test': (a) => {
      const c = creds.get(Number(a.id));
      if (c?.password === 'xato') throw new Error('Login yoki parol noto\'g\'ri (401).');
      const m = c?.mode ?? 'auto';
      const com = comRegistered ? 'COM ulandi: V83.COMConnector (64-bit). Hisobotlar uchun: Хозрасчетный.' : 'COM ulandi: comcntr.dll to\'g\'ridan-to\'g\'ri (64-bit). Hisobotlar uchun: Хозрасчетный.';
      const od = 'OData ulandi: 412 ta obyekt. Hisobotlar uchun: AccountingRegister_Хозрасчетный.';
      const msg = m === 'web' ? '1C oynasi orqali ulandi: ОСВ dan 115 ta hisob o‘qildi.' : m === 'com' ? com : m === 'odata' ? od : `${com} ${od} Hisobotlar COM orqali olinadi.`;
      return { ok: true, message: msg, objects: 412 };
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
      if (!integrations.allowWrite) throw new Error('1C ga yozish o\'chirilgan. Yordam → Sozlamalar → «1C ga yozishga ruxsat» ni yoqing.');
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
    'import.bankCompare': () => methods['import.esfCompare']({}),
    'import.esfCompare': () => ({
      title: 'Soliq hisob-fakturalari ↔ 1C', subtitle: '01.10.2026 — 31.10.2026 · 4 ta ESF, 1C da 4 ta sotuv/xarid',
      columns: [{ key: 'status', title: 'Holat', kind: 'text' }, { key: 'date', title: 'Sana', kind: 'date' }, { key: 'number', title: '№', kind: 'text' }, { key: 'party', title: 'Kontragent', kind: 'text' },
        { key: 'inn', title: 'INN', kind: 'text' }, { key: 'amount', title: 'Faylda', kind: 'money' }, { key: 'amount1c', title: '1C da', kind: 'money' }, { key: 'diff', title: 'Farq', kind: 'money' },
        { key: 'doc', title: '1C hujjati', kind: 'text' }, { key: 'note', title: 'Izoh', kind: 'text' }],
      rows: [
        { status: 'Summa farqli', date: '2026-10-07', number: '77', party: 'Yetkazuvchi', inn: '304444444', amount: 90000, amount1c: 95000, diff: -5000, doc: '0000-000040 от 08.10.2026', note: 'Xarid', _tone: 'warn' },
        { status: '1C da yo\'q', date: '2026-10-09', number: '14', party: 'Yangi', inn: '305555555', amount: 10000, amount1c: null, diff: null, doc: '', note: 'Sotuv', _tone: 'warn' },
        { status: 'Faylda yo\'q', date: '2026-10-20', number: '0000-000020', party: 'Firma', inn: '306666666', amount: null, amount1c: 7000, diff: null, doc: '0000-000020 от 20.10.2026', note: 'Sotuv', _tone: 'warn' },
        { status: 'Mos', date: '2026-10-03', number: '12', party: 'Green', inn: '302222222', amount: 1000000, amount1c: 1000000, diff: 0, doc: '0000-000012 от 03.10.2026', note: 'Sotuv' },
      ],
      totals: null, notes: ['Mos: 1 · Summa farqli: 1 · 1C da yo\'q: 1 · Faylda yo\'q: 1', 'Sinov rejimi — namunaviy ma\'lumot.'],
    }),
    'telegram.digest': (a) => { integrations.digestTime = String(a.time ?? ''); integrations.digestWeekdaysOnly = !!a.weekdaysOnly; return { ...integrations }; },
    'telegram.digestNow': async () => { await new Promise((r) => setTimeout(r, 800)); return { ok: true, message: 'Yuborildi: 6 baza.' }; },
    'reminders.list': () => remState(),
    'reminders.save': (a) => { reminders.push({ ...(a.reminder as Record<string, unknown>), id: 'r' + (reminders.length + 1) }); return remState(); },
    'reminders.remove': (a) => { const i = reminders.findIndex((r) => r.id === a.id); if (i >= 0) reminders.splice(i, 1); return remState(); },
    'rates.get': () => [
      { code: 'USD', name: 'AQSH dollari', rate: 12850.54, diff: -12.3, date: '29.11.2026' }, { code: 'EUR', name: 'Yevro', rate: 13410.2, diff: 8.1, date: '29.11.2026' },
      { code: 'RUB', name: 'Rossiya rubli', rate: 142.6, diff: 0.4, date: '29.11.2026' }, { code: 'CNY', name: 'Xitoy yuani', rate: 1772.9, diff: 0, date: '29.11.2026' },
    ],
    'letters.save': (a) => ({ path: 'C:\\Users\\buxgalter\\Documents\\Ishonch\\Qarz xatlari\\x.docx', name: `${a.kind === 'reminder' ? 'Qarz eslatmalari' : 'Qoldiqni tasdiqlash'} (3 ta).docx`, sentToTelegram: false }),
    'mcp.info': () => ({ running: true, claudeInstalled: true, claudeConnected: false, manualConfig: '{ "mcpServers": { "ishonch": { "command": "C:\\\\Ishonch\\\\Ishonch.exe", "args": ["--mcp"] } } }', readyBases: 6 }),
    'mcp.connectClaude': () => ({ ok: true, message: 'Claude Desktop ga qo\'shildi. Claude Desktop ni to\'liq yopib qayta oching.' }),
    'report.excel': () => ({ path: 'C:\\Users\\buxgalter\\Documents\\Ishonch\\Hisobotlar\\hisobot.xlsx', name: 'hisobot.xlsx', sentToTelegram: false }),
    'write.set': (a) => {
      integrations.allowWrite = !!a.allow;
      journal.unshift({ time: now(), kind: 'settings', base: '', title: a.allow ? '1C ga yozishga ruxsat YOQILDI' : '1C ga yozishga ruxsat o\'chirildi', status: 'done', detail: '' });
      return { ...integrations };
    },
    'journal.list': () => journal.slice(),
    'checks.run': async (a) => {
      await new Promise((r) => setTimeout(r, 600));
      return {
        date: String(a.date), source: 'COM', chart: 'BHMS (O\'zbekiston, 4 xonali)', moneyBalance: 61_650_000,
        kpis: { cash: 600_000, bank: 61_050_000, receivables: 67_950_000, payables: 45_550_000, tax: 18_000_000 }, errors: 1, warnings: 1, topIssue: 'Kassa: 1 kunda kun oxiri qoldig\'i manfiy',
        items: [
          { key: 'cash_days', level: 'error', title: 'Kassa: 1 kunda kun oxiri qoldig\'i manfiy', detail: 'Hujjat sanalarini tekshiring (chiqim kirimdan oldin) yoki yetishmayotgan kirimni kiriting.',
            columns: ['Sana', 'Kirim', 'Chiqim', 'Kun oxiri'], rows: [['21.10.2026', '1 000 000.00', '19 500 000.00', '-2 750 000.00']] },
          { key: 'debts_concentration', level: 'warn', title: 'Debitorlikning 72% qismi bitta kontragentda', detail: 'Green Market: 48 600 000.00. Akt sverka yuboring va to\'lov muddatlarini tekshiring.', columns: null, rows: null },
          { key: 'debts_total', level: 'info', title: 'Debitorlik 67 950 000.00 · kreditorlik 45 550 000.00', detail: 'Bizga qarzdor: 3 ta, biz qarzdormiz: 3 ta kontragent.',
            columns: ['Kontragent', 'Bizga qarz'], rows: [['Green Market', '48 600 000.00'], ['Navbahor Agro', '12 000 000.00'], ['Ishonch Pharm', '7 350 000.00']] },
          { key: 'tax_payable', level: 'info', title: 'To\'lanmagan soliqlar: 18 000 000.00', detail: 'Soliq to\'lov muddatlarini tekshiring.', columns: null, rows: null },
          { key: 'trial_ok', level: 'ok', title: 'ОСВ balansda', detail: 'Dt = Kt (412 650 000.00).', columns: null, rows: null },
        ],
      };
    },
    'checks.batchInfo': () => ({ total: state.bases.length, ready: Math.min(6, state.bases.length), running: false, lastDate: null, lastRows: lastBatch }),
    'checks.batch': async () => {
      const firms = state.bases.slice(0, 6);
      const rows = [];
      for (let i = 0; i < firms.length; i++) {
        await new Promise((r) => setTimeout(r, 350));
        const status = i === 2 ? 'failed' : i % 3 === 0 ? 'error' : i % 3 === 1 ? 'warn' : 'ok';
        const row = { id: `k${firms[i].id}`, firm: `${firms[i].firm} (${firms[i].db})`, status, errors: status === 'error' ? 2 : 0, warnings: status === 'warn' ? 1 : 0,
          topIssue: status === 'error' ? 'ОСВ balanslanmagan' : status === 'warn' ? 'Tovar/materiallarda kredit qoldiq — 1 ta hisob' : 'Joyida',
          money: status === 'failed' ? null : 12_500_000 * (i + 1), error: status === 'failed' ? '1C foydalanuvchi nomi yoki paroli noto\'g\'ri.' : null, seconds: 4.2 };
        rows.push(row);
        emit('checks.progress', row);
      }
      lastBatch = rows;
      journal.unshift({ time: now(), kind: 'checks.batch', base: '', title: `Hamma firmalar tekshiruvi — ${rows.length} baza`, status: 'done', detail: '' });
      return rows;
    },
    'checks.cancel': () => null,
    'checks.export': () => { notice('Sinov rejimi: Excel Hujjatlar\\Ishonch\\Tekshiruv ga saqlanadi'); return { path: 'C:\\Users\\buxgalter\\Documents\\Ishonch\\Tekshiruv\\a.xlsx', name: 'Hamma firmalar tekshiruvi.xlsx', sentToTelegram: false }; },
    'act.parties': () => ['Green Market', 'Artamonov Trade', 'Navbahor Agro', 'Silk Road Logistics', 'Ishonch Pharm'],
    'act.run': (a) => ({
      title: `Akt sverka: ${a.party}`, subtitle: `${String(a.from).split('-').reverse().join('.')} — ${String(a.to).split('-').reverse().join('.')}`,
      columns: [{ key: 'date', title: 'Sana', kind: 'date' }, { key: 'doc', title: 'Hujjat', kind: 'text' }, { key: 'account', title: 'Hisob', kind: 'text' },
        { key: 'dr', title: 'Debet', kind: 'money' }, { key: 'cr', title: 'Kredit', kind: 'money' }],
      rows: [
        { date: String(a.from), doc: 'Boshlang\'ich qoldiq', account: '', dr: 32_000_000, cr: 0 },
        { date: String(a.from).slice(0, 8) + '03', doc: 'Реализация товаров и услуг 0000-000012 от 03.10.2026', account: '4010', dr: 40_000_000, cr: 0 },
        { date: String(a.from).slice(0, 8) + '15', doc: 'Поступление на расчетный счет 0000-000040 от 15.10.2026', account: '4010', dr: 0, cr: 23_400_000 },
      ],
      totals: { date: '', doc: 'Davr aylanmasi', account: '', dr: 40_000_000, cr: 23_400_000 },
      notes: [`${String(a.to).split('-').reverse().join('.')} holatiga ${a.party} ning firma oldidagi qarzi: 48 600 000.00 so'm.`, 'Harakatlar: 2 ta.', 'Sinov rejimi — namunaviy ma\'lumot.'],
    }),
    'act.save': (a) => {
      journal.unshift({ time: now(), kind: 'act', base: 'Firma', title: `Akt sverka: ${a.party}`, status: 'done', detail: `Akt sverka ${a.party}.${a.format}` });
      return { path: `C:\\Users\\buxgalter\\Documents\\Ishonch\\Akt sverka\\Akt sverka ${a.party}.${a.format}`, name: `Akt sverka ${a.party}.${a.format}`, sentToTelegram: !!a.telegram };
    },
    'epos.receipts': () => eposReceipts.map((r) => ({ ...r })),
    'epos.import': () => {
      eposReceipts.unshift({ id: 'c' + (eposReceipts.length + 1), kind: 'sale', time: '2026-11-26 21:22:45', firm: 'Purchase Dream (Jalaquduq)', inn: '307829679', db: 'baza80',
        module: 'YZ231006012930', terminalId: 'YZ231006012930', receiptSeq: '1172', fiscalSign: '851325347854', fiscalTime: '20261126212245', qrUrl: '',
        total: 102_821_264, cash: 0, card: 102_821_264, refundOf: null, refundedBy: null, legacy: false, source: 'communicator', externalId: '1C-1C BR00-000000000853 26.11.2026',
        items: [eposItem('Стиральная машина AVALON AVL-WM 6050 B', '08450001003035037', 2_383_621.34, '010478010915209621Uabc')] });
      emit('epos.changed', null);
      return { message: "Sinov rejimi: Communicator: 29 ta chek ko'rildi, 1 ta yangi qo'shildi." };
    },
    'epos.refund': (a) => {
      const r = eposReceipts.find((x) => x.id === a.id);
      if (!r || r.refundedBy) throw new Error('Bu chek allaqachon qaytarilgan.');
      const id = 'r' + (eposReceipts.length + 1);
      r.refundedBy = id;
      eposReceipts.unshift({ ...r, id, kind: 'refund', time: '2026-11-30 11:05:00', receiptSeq: String(Number(r.receiptSeq) + 40), fiscalSign: '8' + r.fiscalSign.slice(1), refundOf: r.id, refundedBy: null });
      emit('epos.changed', null);
      return { message: `Sinov rejimi: qaytarish cheki № ${Number(r.receiptSeq) + 40} yaratildi.` };
    },
    'unsellable.list': () => unsellable.map((c) => ({ ...c })),
    'unsellable.remove': (a) => {
      const keys = new Set((a.items as { inn: string; db: string; code: string }[]).map((k) => `${k.inn}|${k.db}|${k.code}`));
      for (let i = unsellable.length - 1; i >= 0; i--) if (keys.has(`${unsellable[i].inn}|${unsellable[i].db}|${unsellable[i].code}`)) unsellable.splice(i, 1);
      return null;
    },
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
    'multiOsv.bases': () => state.bases.slice(0, 6).map((b) => ({ id: b.id, firm: b.firm, db: b.db })),
    'multiOsv.cancel': () => null,
    'multiOsv.run': (a) => {
      const ids = a.ids as number[];
      const rows = ids.map((id, i) => {
        const b = state.bases.find((x) => x.id === id)!;
        const ok = i % 4 !== 3;
        const r = { id, firm: b.firm, db: b.db, status: ok ? 'ok' : 'failed', rows: ok ? 12 + i : 0, closeDr: ok ? 15400000 + i * 1000 : null, closeCr: ok ? 0 : null,
          error: ok ? null : '1C ga ulanib bo\'lmadi: litsenziya yo\'q', seconds: 8 + i };
        emit('multiOsv.progress', r);
        return r;
      });
      return { rows, file: { path: `C:\Users\Hujjatlar\Ishonch\Hisobotlar\ОСВ ${a.account}.xlsx`, name: `ОСВ ${a.account} (${ids.length} firma).xlsx`, sentToTelegram: false } };
    },
    'bankPost.rules': () => { notice('Sinov rejimi: qoidalar fayli Bloknotda ochiladi'); return null; },
    'automation.cancel': () => null,
    'purchase.warehouses': () => ['Основной склад', 'Markirovka', 'Bez markirovka', 'Mebel'],
    'bankPost.run': (a) => docJobSample("Bank o'tkazish", !!a.ids, [
      ['Kirim', 'Uzcard SmartVista', 1250000, 'ready', "qoida «smartvista»; Вид операции: «Оплата от покупателя» → «Поступления от продаж по платежным картам…»; Счет расчетов: «» → «5720»"],
      ['Chiqim', 'Услуга банка', 15000, 'ready', 'qoida «комиссия за»; Статья ДДС: «» → «Расходы на услуги банков»'],
      ['Chiqim', 'Green Market', 3400000, 'ready', 'namuna 112 (14.10.2026): ДоговорКонтрагента=Основной договор, СтатьяДвиженияДенежныхСредств=Оплата поставщикам'],
      ['Kirim', 'Янги Хамкор', 800000, 'manual', "bu kontragentning oldingi o'tkazilgan hujjati yo'q — namuna topilmadi"],
    ]),
    'purchase.run': (a) => docJobSample("Kirim to'ldirish", !!a.ids, [
      ['Kirim', 'Green Market', 5600000, 'ready', `tovar (4 qator, markirovkali) → sklad «${String(a.marked) || 'Markirovka'}»; bo'linma «${String(a.division)}»`],
      ['Kirim', 'Mebel Lux', 2100000, 'ready', `tovar (2 qator, mebel) → sklad «${String(a.furniture) || String(a.unmarked)}»`],
      ['Kirim', 'IT Servis', 900000, 'manual', "bu kontragentning oxirgi 3 oyda o'tkazilgan xizmatli kirimi yo'q — hisoblarni qo'lda kiriting"],
    ]),
    'state.get': () => structuredClone(state),
    'base.select': (a) => { state.selectedId = Number(a.id); return null; },
    'base.unselect': () => { state.selectedId = null; return null; },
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
    'update.setToken': (a) => {
      emit('update.status', { checking: false, banner: null, hasToken: !!a.token });
      notice(a.token ? 'Sinov rejimi: yangilash paroli saqlandi' : 'Sinov rejimi: yangilash paroli o\'chirildi');
      return null;
    },
    'keys.list': () => ({ keys: mockKeys.map((k) => ({ ...k })), error: '' }),
    'keys.save': (a) => { const k = mockKeys.find((x) => x.serial === a.serial); if (k) k.hasPassword = true; notice('Sinov rejimi: kalit paroli saqlandi'); return null; },
    'keys.active': (a) => { const k = mockKeys.find((x) => x.serial === a.serial); if (k) k.active = !!a.active; return null; },
    'keys.remove': (a) => { const k = mockKeys.find((x) => x.serial === a.serial); if (k) k.hasPassword = false; return null; },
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
  if (kind === 'accountAnalysis') {
    const rows = [['4010', 'Xaridorlar', 24_500_000, 0], ['6010', 'Yetkazib beruvchilar', 0, 18_900_000], ['6710', 'Ish haqi', 0, 6_200_000]]
      .map(([corr, name, dr, cr]) => ({ corr, name, dr, cr }));
    return { title: 'Hisob tahlili: 5010 Kassa', subtitle: period, columns: [{ key: 'corr', title: 'Korr. hisob', kind: 'text' }, { key: 'name', title: 'Nomi', kind: 'text' }, m('dr', 'Dt aylanma'), m('cr', 'Kt aylanma')],
      rows, totals: { corr: '', name: 'Jami', dr: 24_500_000, cr: 25_100_000 }, notes: ['Boshlang\'ich qoldiq: 1 200 000.00; oxirgi qoldiq: 600 000.00.', 'Sinov rejimi — namunaviy ma\'lumot.'] };
  }
  if (kind === 'aging') {
    return { title: 'Debitorlik muddati (FIFO)', subtitle: `${to.split('-').reverse().join('.')} holatiga · 4010`,
      columns: [{ key: 'party', title: 'Xaridor', kind: 'text' }, m('debt', 'Qarz'), m('d30', '0–30 kun'), m('d60', '31–60'), m('d90', '61–90'), m('d90p', '90+'), { key: 'days', title: 'Eng eski (kun)', kind: 'text' }],
      rows: [{ party: 'Green Market', debt: 48_600_000, d30: 20_000_000, d60: 10_000_000, d90: 0, d90p: 18_600_000, days: '140', _tone: 'warn' },
        { party: 'Navbahor Agro', debt: 12_000_000, d30: 12_000_000, d60: 0, d90: 0, d90p: 0, days: '12' }],
      totals: { party: 'Jami: 2 ta', debt: 60_600_000, d30: 32_000_000, d60: 10_000_000, d90: 0, d90p: 18_600_000, days: '' },
      notes: ['90 kundan oshgan: 18 600 000.00 (31%). Bu xaridorlarga akt sverka va qarz xati yuboring.', 'Sinov rejimi — namunaviy ma\'lumot.'] };
  }
  if (kind === 'sales') {
    return { title: 'Sotuv — xaridorlar bo\'yicha (ABC)', subtitle: period,
      columns: [{ key: 'party', title: 'Xaridor', kind: 'text' }, m('sum', 'Sotuv'), { key: 'share', title: 'Ulush', kind: 'text' }, { key: 'abc', title: 'ABC', kind: 'text' }, m('prev', 'Oldingi davr'), { key: 'change', title: 'O\'zgarish', kind: 'text' }],
      rows: [{ party: 'Green Market', sum: 96_000_000, share: '64.0%', abc: 'A', prev: 80_000_000, change: '+20%' }, { party: 'Navbahor Agro', sum: 42_000_000, share: '28.0%', abc: 'B', prev: 45_000_000, change: '-7%' },
        { party: 'Ishonch Pharm', sum: 12_000_000, share: '8.0%', abc: 'C', prev: 0, change: 'yangi' }],
      totals: { party: 'Jami', sum: 150_000_000, share: '100%', abc: '', prev: 125_000_000, change: '' }, notes: ['Sinov rejimi — namunaviy ma\'lumot.'] };
  }
  if (kind === 'stock' || kind === 'fixedAssets') {
    const rows: ReportRow[] = kind === 'stock'
      ? [{ account: '2910', item: 'Shakar 50 kg', qty: '120', price: 650_000, amount: 78_000_000 }, { account: '2910', item: 'Un 1-nav', qty: '-4', price: 0, amount: -1_600_000, _tone: 'warn' as const }]
      : [{ account: '0130', item: 'Kompyuter HP', qty: '3', price: 9_000_000, amount: 27_000_000 }, { account: '0150', item: 'Damas', qty: '1', price: 85_000_000, amount: 85_000_000 }];
    return { title: kind === 'stock' ? 'Ombor qoldig\'i (tovar va materiallar)' : 'Asosiy vositalar', subtitle: `${to.split('-').reverse().join('.')} holatiga`,
      columns: [{ key: 'account', title: 'Hisob', kind: 'text' }, { key: 'item', title: 'Nomenklatura', kind: 'text' }, { key: 'qty', title: 'Miqdor', kind: 'text' }, m('price', 'O\'rtacha narx'), m('amount', 'Summa')],
      rows, totals: { account: '', item: 'Jami', qty: '', price: 0, amount: rows.reduce((s, r) => s + (r.amount as number), 0) }, notes: ['Sinov rejimi — namunaviy ma\'lumot.'] };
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
