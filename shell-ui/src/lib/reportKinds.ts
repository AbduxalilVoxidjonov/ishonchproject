import {
  ArrowLeftRight, BookOpen, Boxes, Building2, ClipboardList, FileUp, GitCompare, Handshake, Hourglass, Landmark, Layers, Mail, Package, PackageCheck, Scale, Search, Stamp, TrendingUp, Wallet, type LucideIcon,
} from 'lucide-react';
import type { ReportKind } from './types';

/** Hisobotlar sahifasidagi bitta tur (hisobot yoki vosita). Chap menyuda yo'nalishlar bo'yicha turadi. */
export type ReportTabId = ReportKind | 'act' | 'letters' | 'compare' | 'bankImport' | 'multiOsv' | 'vedomost' | 'materialCom' | 'dtkt' | 'bankPost' | 'purchaseFill';

/** O'z sahifasi bor turlar (Hisobotlar sahifasining umumiy formasi emas) — App ularni alohida chizadi. */
export const ownPageKinds: ReportTabId[] = ['multiOsv', 'vedomost', 'materialCom', 'dtkt', 'bankPost', 'purchaseFill'];

export type ReportKindDef = {
  id: ReportTabId;
  title: string;
  hint: string;
  icon: LucideIcon;
  singleDate?: boolean;
  file?: 'bank' | 'compare';
};

export const reportKinds: ReportKindDef[] = [
  { id: 'trialBalance', title: 'ОСВ', hint: 'Aylanma-saldo vedomosti — barcha hisoblar', icon: BookOpen },
  { id: 'vedomost', title: 'Vedomost', hint: "Оборотно-сальдовая ведомость — barcha bazalardan COM orqali, Excel va JSON", icon: ClipboardList },
  { id: 'accountAnalysis', title: 'Hisob tahlili', hint: 'Bitta hisob qaysi hisoblar bilan qancha aylanma qilgan (korrespondensiya)', icon: Search },
  { id: 'materialCom', title: 'Tovar astatka', hint: "Tovarlar IKPU kodi bilan oyma-oy (miqdor va summa) — barcha bazalardan COM orqali", icon: Boxes },
  { id: 'dtkt', title: 'Dt--Kt', hint: "Dt–Kt (yangi bo'lim)", icon: ArrowLeftRight },
  { id: 'cash', title: 'Kassa', hint: 'Kassa kunma-kun, manfiy kunlar', icon: Wallet },
  { id: 'bank', title: 'Bank', hint: 'Bank hisoblari kunma-kun', icon: Landmark },
  { id: 'debts', title: 'Qarzlar', hint: 'Debitor/kreditor kontragentlar bo\'yicha', icon: Scale, singleDate: true },
  { id: 'aging', title: 'Qarz muddati', hint: 'Xaridorlar qarzi necha kundan beri to\'lanmagan (0–30, 31–60, 61–90, 90+)', icon: Hourglass, singleDate: true },
  { id: 'sales', title: 'Sotuv', hint: 'Xaridorlar bo\'yicha sotuv: ulush, ABC, oldingi davr bilan solishtirish', icon: TrendingUp },
  { id: 'stock', title: 'Ombor', hint: 'Tovar va materiallar qoldig\'i: miqdor, summa, manfiylar', icon: Package, singleDate: true },
  { id: 'fixedAssets', title: 'Asosiy vositalar', hint: 'Asosiy vositalar boshlang\'ich qiymati', icon: Building2, singleDate: true },
  { id: 'act', title: 'Akt sverka', hint: 'Kontragent bilan solishtirma dalolatnoma — Word yoki Excel', icon: Handshake },
  { id: 'letters', title: 'Qarz xatlari', hint: 'Har kontragentga alohida sahifa: qarz eslatmasi yoki qoldiqni tasdiqlash akti (Word)', icon: Mail, singleDate: true },
  { id: 'compare', title: 'Solishtirish', hint: 'Bank ko\'chirmasi yoki soliq hisob-fakturalari (ESF) ↔ 1C hujjatlari: mos, farqli, 1C da yo\'q', icon: GitCompare, file: 'compare' },
  { id: 'multiOsv', title: "Ko'p baza ОСВ", hint: "Bitta hisob bo'yicha ОСВ — bir nechta bazadan bitta Excel ga", icon: Layers },
  { id: 'bankPost', title: "Bank o'tkazish", hint: "O'tkazilmagan bank hujjatlarini to'ldirib o'tkazish (avval tekshiruv)", icon: Stamp },
  { id: 'purchaseFill', title: "Kirim to'ldirish", hint: "Didox/ЭДО kirimlarini sklad va hisoblar bilan to'ldirib o'tkazish (avval tekshiruv)", icon: PackageCheck },
  { id: 'bankImport', title: 'Bank importi', hint: 'Bank-klient fayli (1CClientBankExchange) — 1C bilan solishtirib ko\'rish', icon: FileUp, file: 'bank' },
];

export const reportKindIds = reportKinds.map((k) => k.id);

export const findReportKind = (id: ReportTabId) => reportKinds.find((k) => k.id === id) ?? reportKinds[0];
