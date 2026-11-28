import type { LucideIcon } from 'lucide-react';
import {
  Ban, Calculator, Database, FileSignature, FileSpreadsheet, GitCompareArrows, Globe, Landmark, PackageOpen,
  Receipt, ScanSearch, Scale, Tag, Users, Zap,
} from 'lucide-react';
import type { AppTarget, BaseAction } from './types';

export type SectionId = 'bases' | 'sales' | 'accounting' | 'tax' | 'apps' | 'help';

/**
 * Bitta amal (tugma). base — tanlangan baza shart; baseOptional — baza bo'lsa o'sha firma uchun, bo'lmasa umumiy;
 * app — bazaga bog'liq emas. C# tomonida har biri MainForm dagi mavjud Open… metodini chaqiradi.
 */
export interface ActionDef {
  key: string;
  title: string;
  description: string;
  icon: LucideIcon;
  section: SectionId;
  run:
    | { kind: 'base'; action: BaseAction }
    | { kind: 'baseOptional'; action: BaseAction; fallback: AppTarget }
    | { kind: 'app'; target: AppTarget };
  primary?: boolean;
  /** Haqiqiy fiskal yoki 1C ga yozuvchi amal: kartada ogohlantirish belgisi. */
  writes?: boolean;
}

export const actions: ActionDef[] = [
  {
    key: 'oneC', title: '1C bazani ochish', description: 'Tanlangan bazaning 1C veb-mijozi yangi tabda ochiladi.',
    icon: Database, section: 'bases', run: { kind: 'base', action: 'oneC' }, primary: true,
  },
  {
    key: 'soliq', title: 'my.soliq.uz', description: 'Firma INN i uchun alohida profilda soliq kabineti. ERI kalitni o\'zingiz tanlaysiz.',
    icon: Globe, section: 'tax', run: { kind: 'baseOptional', action: 'soliq', fallback: 'soliq' },
  },
  {
    key: 'marking', title: 'Markirovkali chek', description: 'Inventarizatsiya, Подбор, natsenka va provesti — avtomatik. E-POS orqali sotish panelda.',
    icon: Tag, section: 'sales', run: { kind: 'base', action: 'marking' }, writes: true,
  },
  {
    key: 'unmarked', title: 'Markirovkasiz sotish', description: 'Umumiy summani cheklarga bo\'lib, Реализация hujjatlarini tayyorlaydi.',
    icon: PackageOpen, section: 'sales', run: { kind: 'base', action: 'unmarked' }, writes: true,
  },
  {
    key: 'markCheck', title: 'Markirovka tekshirish', description: 'Kodlar ro\'yxatini my.soliq.uz da tekshiradi (1C ga tegmaydi).',
    icon: ScanSearch, section: 'sales', run: { kind: 'baseOptional', action: 'markCheck', fallback: 'markCheck' },
  },
  {
    key: 'unsellable', title: 'Sotib bo\'lmaydigan markirovkalar', description: 'Barcha bazalardan yig\'ilgan rad etilgan kodlar: firma, sklad, mahsulot bo\'yicha.',
    icon: Ban, section: 'sales', run: { kind: 'app', target: 'unsellable' },
  },
  {
    key: 'debtor', title: 'Debitor / kreditor', description: 'ОСВ: 4010, 4310, 6010, 6310 kontragentlar bo\'yicha.',
    icon: Scale, section: 'accounting', run: { kind: 'base', action: 'debtor' },
  },
  {
    key: 'batchDebtor', title: 'Hamma bazalar: debitor/kreditor', description: 'Tanlangan bazalar bo\'yicha bitta xls fayl.',
    icon: FileSpreadsheet, section: 'accounting', run: { kind: 'app', target: 'batchDebtor' },
  },
  {
    key: 'u4790', title: '4790 to\'ldiruvchi', description: '«ОСВ по счету 4790» dagi qoldiqlardan qo\'lda operatsiya qatorlari. Saqlamaydi.',
    icon: Calculator, section: 'accounting', run: { kind: 'base', action: 'u4790' }, writes: true,
  },
  {
    key: 'doverennost', title: 'Dovernis yaratish', description: 'Excel\'dan «Доверенности» hujjatlari: oxirgisidan nusxa, «Записать».',
    icon: Receipt, section: 'accounting', run: { kind: 'base', action: 'doverennost' }, writes: true,
  },
  {
    key: 'solishtiruv', title: 'Solishtiruv', description: 'Ombor va Didox solishtiruvi (Solishtiruv dasturi ichida).',
    icon: GitCompareArrows, section: 'tax', run: { kind: 'app', target: 'solishtiruv' },
  },
  {
    key: 'elektr', title: 'Elektr (HET)', description: 'cabinet.het.uz kabinetlari: parallel yig\'ish, oylik tarix.',
    icon: Zap, section: 'apps', run: { kind: 'app', target: 'elektr' },
  },
  {
    key: 'crm', title: 'Main Ishonch (CRM)', description: 'Shartnomani Didox\'dan to\'ldirish, Бухгалтерия arizalarini kuzatish.',
    icon: FileSignature, section: 'apps', run: { kind: 'app', target: 'crm' },
  },
];

export interface SectionDef {
  id: SectionId;
  title: string;
  subtitle: string;
  icon: LucideIcon;
}

export const sections: SectionDef[] = [
  { id: 'bases', title: 'Bazalar', subtitle: 'Firmani tanlang va kerakli ishni boshlang', icon: Users },
  { id: 'sales', title: 'Savdo va markirovka', subtitle: 'Cheklar, markirovka kodlari, E-POS', icon: Tag },
  { id: 'accounting', title: 'Hisob-kitob', subtitle: 'Debitor/kreditor, 4790, dovernislar', icon: Calculator },
  { id: 'tax', title: 'Soliq', subtitle: 'my.soliq.uz va solishtiruv', icon: Landmark },
  { id: 'apps', title: 'Ilovalar', subtitle: 'Elektr va Main Ishonch', icon: Zap },
];

export const actionsIn = (section: SectionId) => actions.filter((a) => a.section === section);

export const needsBase = (a: ActionDef) => a.run.kind === 'base';
