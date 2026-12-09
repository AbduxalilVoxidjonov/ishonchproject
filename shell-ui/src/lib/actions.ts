import type { LucideIcon } from 'lucide-react';
import {
  Building2, Calculator, Database, FileSpreadsheet, FileText, FileSignature, Globe, PackageOpen,
  Receipt, ScanSearch, Scale, Tag, Zap,
} from 'lucide-react';
import type { AppTarget, BaseAction } from './types';

/** Interfeysdagi sahifalar: bazalar, hisobotlar va yordam. Qolgan hamma narsa — amal (tab yoki panel ochadi). */
export type SectionId = 'bases' | 'today' | 'reports' | 'ai' | 'unsellable' | 'epos' | 'journal' | 'help';

export const sectionIds: SectionId[] = ['bases', 'today', 'reports', 'ai', 'unsellable', 'epos', 'journal', 'help'];

/** Reliz ko'rinishida qoladigan bo'limlar (qolganlari faqat sinov nusxasida). */
export const releaseSections: SectionId[] = ['bases', 'epos', 'unsellable', 'help'];

/** O'ng paneldagi guruh (tanlangan baza bilan ishlaydigan amallar). */
export type GroupId = 'main' | 'sales' | 'accounting';

/**
 * Bitta amal. Har bir amal interfeysda FAQAT BITTA joyda turadi:
 * - base / baseOptional — Bazalar sahifasining o'ng panelida (guruh bo'yicha);
 * - app — chap menyuning «Vositalar» qismida (bazaga bog'liq emas, bosilsa o'z tabi ochiladi).
 * Ctrl+K qidiruvi hammasini topadi. C# tomonida har biri MainForm dagi mavjud Open… metodini chaqiradi.
 */
export interface ActionDef {
  key: string;
  title: string;
  /** O'ng panelda nom tagida ikkinchi qatorda ko'rinadi. */
  subtitle?: string;
  description: string;
  icon: LucideIcon;
  run:
    | { kind: 'base'; action: BaseAction; group: GroupId }
    | { kind: 'baseOptional'; action: BaseAction; fallback: AppTarget; group: GroupId }
    | { kind: 'app'; target: AppTarget };
  primary?: boolean;
  /** Chap menyu uchun qisqa nom (to'liq nomi sichqoncha ustida ko'rinadi). */
  short?: string;
  /** 1C ga yozadi yoki haqiqiy fiskal chek yaratadi: yonida ogohlantirish belgisi. */
  writes?: boolean;
}

const allActions: ActionDef[] = [
  // ---- o'ng panel: tanlangan baza ----
  {
    key: 'oneC', title: '1C bazani ochish', description: 'Tanlangan bazaning 1C veb-mijozi yangi tabda ochiladi.',
    icon: Database, run: { kind: 'base', action: 'oneC', group: 'main' }, primary: true,
  },
  {
    key: 'soliq', title: 'my.soliq.uz', description: 'Firma INN i uchun alohida profilda soliq kabineti; baza tanlanmagan bo\'lsa — umumiy.',
    icon: Globe, run: { kind: 'baseOptional', action: 'soliq', fallback: 'soliq', group: 'main' },
  },
  {
    key: 'marking', title: 'Markirovkali chek', description: 'Inventarizatsiya, Подбор, natsenka va provesti — avtomatik. E-POS orqali sotish panelda.',
    icon: Tag, run: { kind: 'base', action: 'marking', group: 'sales' }, writes: true,
  },
  {
    key: 'unmarked', title: 'Markirovkasiz sotish', description: 'Umumiy summani cheklarga bo\'lib, Реализация hujjatlarini tayyorlaydi.',
    icon: PackageOpen, run: { kind: 'base', action: 'unmarked', group: 'sales' }, writes: true,
  },
  {
    key: 'markCheck', title: 'Markirovka tekshirish', description: 'Kodlar ro\'yxatini my.soliq.uz da tekshiradi (1C ga tegmaydi).',
    icon: ScanSearch, run: { kind: 'baseOptional', action: 'markCheck', fallback: 'markCheck', group: 'sales' },
  },
  {
    key: 'debtor', title: 'Debitor/kreditor', subtitle: 'Оборотно-сальдовая ведомость',
    description: 'Tanlangan baza: ОСВ (4010, 4310, 6010, 6310 kontragentlar bo\'yicha), 1C ning «Сохранить» tugmasi bilan Excelga (.xls).',
    icon: Scale, run: { kind: 'base', action: 'debtor', group: 'accounting' },
  },
  {
    key: 'doverennost', title: 'Dovernis yaratish', description: 'Excel\'dan «Доверенности» hujjatlari: oxirgisidan nusxa, «Записать».',
    icon: Receipt, run: { kind: 'base', action: 'doverennost', group: 'accounting' }, writes: true,
  },
  {
    key: 'u4790', title: '4790 to\'ldiruvchi', description: '«ОСВ по счету 4790» dagi qoldiqlardan qo\'lda operatsiya qatorlari. Saqlamaydi.',
    icon: Calculator, run: { kind: 'base', action: 'u4790', group: 'accounting' }, writes: true,
  },

  // ---- chap menyu: vositalar (bazaga bog'liq emas) ----
  {
    key: 'elektr', title: 'Elektr (HET)', description: 'cabinet.het.uz kabinetlari: parallel yig\'ish, oylik tarix.',
    icon: Zap, run: { kind: 'app', target: 'elektr' },
  },
  {
    key: 'crm', title: 'Main Ishonch (CRM)', description: 'Shartnomani Didox\'dan to\'ldirish, arizalarni kuzatish.',
    icon: FileSignature, run: { kind: 'app', target: 'crm' },
  },
  {
    key: 'didox', title: 'Didox', description: 'didox.uz — elektron hujjatlar (hisob-faktura, shartnoma) kabineti.',
    icon: FileText, run: { kind: 'app', target: 'didox' },
  },
  {
    key: 'cheklar', title: 'Soliqdan cheklarni yuklash',
    description: 'my.soliq.uz: fiskal modullar cheklarini oyma-oy Excelga yuklash, IKPU bo\'yicha sotuv va 1C kirimi bilan solishtirish.',
    icon: FileSpreadsheet, run: { kind: 'app', target: 'cheklar' },
  },
  {
    key: 'soliqCabinet', title: 'Soliq kabineti',
    description: "my.soliq.uz (ERI kalit bilan, faqat o'qish): qarz va ortiqcha to'lov, to'lovlar, solishtirma dalolatnoma, fakturalar, kassalar, korxona ma'lumotlari.",
    icon: Building2, run: { kind: 'app', target: 'soliqCabinet' },
  },
  {
    key: 'ijara', title: 'Ijara',
    description: "ijara.soliq.uz (ERI kalit bilan, faqat o'qish): kiruvchi va chiquvchi ijara shartnomalari, tanlanganlarning Guvohnomasini (PDF) papkaga yuklash.",
    icon: FileSignature, run: { kind: 'app', target: 'ijara' },
  },
  {
    key: 'unmarkedCom', title: 'COM orqali markirovkasiz',
    description: 'Markirovkasiz sotish 1C oynasisiz — COM orqali (sinov: faqat TestDB11 bazasi).',
    icon: PackageOpen, run: { kind: 'app', target: 'unmarkedCom' }, writes: true,
  },
  {
    key: 'markedCom', title: 'COM orqali markirovkali',
    description: 'Markirovkali sotish 1C oynasisiz — COM orqali (sinov: faqat TestDB11 bazasi).',
    icon: Tag, run: { kind: 'app', target: 'markedCom' }, writes: true,
  },
];

export const groups: { id: GroupId; title: string }[] = [
  { id: 'main', title: 'Asosiy' },
  { id: 'sales', title: 'Savdo va markirovka' },
  { id: 'accounting', title: 'Hisob-kitob' },
];

/** Joriy platformadagi amallar (macOS da faqat «1C ni ochish» — veb-mijoz brauzerda; qolganlari Windows panellari). */
export let actions: ActionDef[] = allActions;

/** Chap menyudagi vositalar. */
export let tools: ActionDef[] = allActions.filter((a) => a.run.kind === 'app');

/** Holat kelganda bir marta chaqiriladi (ES modul bog'lanishlari jonli — import qilganlar yangisini ko'radi). */
export function setPlatform(platform: 'windows' | 'mac') {
  onMac = platform === 'mac';
  actions = platform === 'mac' ? allActions.filter((a) => a.key === 'oneC') : allActions;
  tools = actions.filter((a) => a.run.kind === 'app');
}

/**
 * O'ng panelda ko'rinmaydigan amallar (Windows): «1C bazani ochish» — baza ustida ikki marta bosilsa ochiladi;
 * my.soliq.uz — chap menyuda, «Bazalar» ostida. Ikkalasi ham Ctrl+K qidiruvida qoladi.
 * macOS da o'ng panelda yagona amal — «1C ni ochish», u ko'rinadi.
 */
const offPanel = new Set(['oneC', 'soliq']);
let onMac = false;

export const baseActionsIn = (group: GroupId) =>
  actions.filter((a) => a.run.kind !== 'app' && a.run.group === group && (onMac || !offPanel.has(a.key)));
